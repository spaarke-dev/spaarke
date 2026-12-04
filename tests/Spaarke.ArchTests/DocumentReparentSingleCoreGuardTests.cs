using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 159 (uac-r2 review 2026-12-04, M2 / R2-M1a): a document is re-filed through ONE core,
/// <c>DocumentRefileCore</c>. No other code calls <c>IRecordOwnershipResolver.ReparentAsync</c> for <c>sprk_document</c>.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> A document re-file is more than <c>ReparentAsync</c>: the AppendTo check as the caller, the isolation read
/// before the move, <c>SecureExitCaller</c>, the ancestor restamp and the after-refile reconcile, in that order. A writer that
/// calls <c>ReparentAsync</c> for a document by itself skips the steps around it with no compile error. The email filing
/// mirror (task 154) and the delegated document re-file (task 156) must call the core instead.</para>
/// <para><b>What counts.</b> Every member-access call <c>.ReparentAsync(</c> in <c>src/server/**</c>, comments stripped. The
/// table is the <c>EntityLogicalName = …</c> set inside the call's own parentheses:</para>
/// <list type="bullet">
/// <item>the core (<see cref="CoreFile"/>): allowed, and it must be seen (non-vacuity);</item>
/// <item>the literal <c>"sprk_document"</c> anywhere else: a violation;</item>
/// <item>another string literal (<c>"sprk_communication"</c>): not a document, allowed and listed in the census message;</item>
/// <item>anything else (a variable table, or a request built outside the call): a violation unless the file is in
/// <see cref="GenericCallerBaseline"/> with that exact count. The baseline is the four generic writers that can reach
/// <c>sprk_document</c> through a variable table; their runtime delegation to the core is task 156. An entry whose file no
/// longer makes such a call is reported STALE (the ratchet).</item>
/// </list>
/// <para><b>Limits.</b> A method-group reference (<c>resolver.ReparentAsync</c> passed as a delegate) and a call through
/// reflection are not seen. A source scan reads text, not types.</para>
/// <para><b>Controls.</b> <see cref="Guard_MustFire_ASeededDocumentReparentOutsideTheCore_IsReported"/> and
/// <see cref="Guard_MustFire_AFifthGenericCaller_IsReported"/> run the detector over seeded source;
/// <see cref="Guard_MustNotFire_TheCoreAnotherTableAndAComment_ReportNothing"/> runs it over the sanctioned shapes.</para>
/// </remarks>
public class DocumentReparentSingleCoreGuardTests
{
    /// <summary>The one document re-file core, relative to the repo root with <c>/</c> separators.</summary>
    private const string CoreFile = "src/server/api/Sprk.Bff.Api/Services/Documents/DocumentRefileCore.cs";

    private const string DocumentTableLiteral = "\"sprk_document\"";

    /// <summary>One generic caller in the ratchet baseline: the file, how many variable-table calls it makes, and why.</summary>
    private sealed record BaselineEntry(string File, int Calls, string Reason);

    /// <summary>
    /// The ratchet baseline (review R2-M1a): generic writers that pass a variable table, so they can reach
    /// <c>sprk_document</c>. A new entry needs a reason and a task; an entry that no longer calls must be removed.
    /// </summary>
    private static readonly IReadOnlyList<BaselineEntry> GenericCallerBaseline = new[]
    {
        new BaselineEntry("src/server/api/Sprk.Bff.Api/Services/Dataverse/OwnedChildWrite.cs", 1,
            "The browser re-file routes and the chat update tool (OwnedChildWrite.RefileAsync), any child table. Task 156."),
        new BaselineEntry("src/server/api/Sprk.Bff.Api/Services/Dataverse/DataverseUpdateHandler.cs", 1,
            "The generic Dataverse update handler (EntityReference values), any child table. Task 156."),
        new BaselineEntry("src/server/api/Sprk.Bff.Api/Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs", 1,
            "The Update Record action core (lookups), any child table. Task 156."),
        new BaselineEntry("src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingEndpoints.cs", 1,
            "The field-mapping push to a child record (targetEntity), any child table. Task 156."),
    };

    private static readonly Regex ReparentCall = new(@"\.\s*ReparentAsync\s*\(", RegexOptions.Compiled);

    private static readonly Regex EntityLogicalNameSet = new(@"\bEntityLogicalName\s*=\s*([^,\r\n}]+)", RegexOptions.Compiled);

    private static readonly Regex StringLiteral = new("^\"[^\"]*\"$", RegexOptions.Compiled);

    /// <summary>One <c>.ReparentAsync(</c> call: where it is and the table expression it passes (null: not set in the call).</summary>
    private sealed record ReparentCallSite(string File, int Line, string? Table);

    /// <summary>The calls in <paramref name="files"/> (repo-relative path with <c>/</c> separators, and the lines).</summary>
    private static IReadOnlyList<ReparentCallSite> CallsIn(IEnumerable<(string File, IReadOnlyList<string> Lines)> files)
    {
        var calls = new List<ReparentCallSite>();
        foreach (var (file, lines) in files)
        {
            var code = SourceScan.CodeText(lines);
            foreach (Match call in ReparentCall.Matches(code))
            {
                var open = call.Index + call.Length - 1;
                var arguments = ArgumentsFrom(code, open);
                var set = EntityLogicalNameSet.Match(arguments);
                calls.Add(new ReparentCallSite(file, SourceScan.LineOf(code, call.Index), set.Success ? set.Groups[1].Value.Trim() : null));
            }
        }

        return calls;
    }

    /// <summary>The text inside the parentheses that open at <paramref name="open"/>, up to the balancing close.</summary>
    private static string ArgumentsFrom(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '(')
                depth++;
            else if (code[i] == ')' && --depth == 0)
                return code.Substring(open + 1, i - open - 1);
        }

        return code[(open + 1)..];
    }

    /// <summary>The detector: every call that breaks the rule, and every stale baseline entry.</summary>
    private static List<string> Problems(IReadOnlyList<ReparentCallSite> calls, IReadOnlyList<BaselineEntry> baseline)
    {
        var problems = new List<string>();
        var generic = new Dictionary<string, List<ReparentCallSite>>(StringComparer.Ordinal);

        foreach (var call in calls.OrderBy(c => c.File, StringComparer.Ordinal).ThenBy(c => c.Line))
        {
            if (call.File == CoreFile)
                continue;
            if (string.Equals(call.Table, DocumentTableLiteral, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"DOCUMENT re-file outside the core: {call.File}:{call.Line} calls ReparentAsync for sprk_document. " +
                             "Call DocumentRefileCore.RefileAsync instead.");
                continue;
            }

            if (call.Table is { } table && StringLiteral.IsMatch(table))
                continue;

            if (!generic.TryGetValue(call.File, out var sites))
                generic[call.File] = sites = new List<ReparentCallSite>();
            sites.Add(call);
        }

        var allowed = baseline.ToDictionary(b => b.File, StringComparer.Ordinal);
        foreach (var (file, sites) in generic.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var lines = string.Join(", ", sites.Select(s => s.Line));
            if (!allowed.TryGetValue(file, out var entry))
                problems.Add($"NEW generic ReparentAsync caller: {file} (line {lines}, table {sites[0].Table ?? "not set in the call"}). " +
                             "It can reach sprk_document: re-file a document through DocumentRefileCore, or pass a literal non-document table.");
            else if (sites.Count != entry.Calls)
                problems.Add($"Generic caller {file} now makes {sites.Count} variable-table ReparentAsync calls (line {lines}); the baseline allows {entry.Calls}.");
        }

        foreach (var entry in baseline)
        {
            if (!generic.ContainsKey(entry.File))
                problems.Add($"STALE baseline entry {entry.File}: it no longer calls ReparentAsync with a variable table — remove it (the ratchet).");
        }

        return problems;
    }

    private static IReadOnlyList<ReparentCallSite> ServerCalls() =>
        CallsIn(SourceScan.ServerSourceFiles().Select(f =>
            (SourceScan.Relative(f).Replace('\\', '/'), (IReadOnlyList<string>)File.ReadAllLines(f))));

    [Fact]
    public void ReparentAsyncForADocument_IsCalledOnlyByTheDocumentRefileCore()
    {
        var calls = ServerCalls();

        // Non-vacuity: the core is seen calling ReparentAsync exactly once, and the scan sees the other callers.
        Assert.True(calls.Count(c => c.File == CoreFile) == 1,
            $"{CoreFile} should be seen calling ReparentAsync once — the scan lost its signal. Seen: " +
            string.Join("; ", calls.Select(c => $"{c.File}:{c.Line}")));
        Assert.True(calls.Count >= 1 + GenericCallerBaseline.Count,
            "The scan saw fewer ReparentAsync calls than the core plus the baseline — it lost its signal. Seen: " +
            string.Join("; ", calls.Select(c => $"{c.File}:{c.Line}")));

        var problems = Problems(calls, GenericCallerBaseline);

        Assert.True(problems.Count == 0,
            "A document is re-filed only through DocumentRefileCore (task 159, uac-r2 review R2-M1a): it runs the AppendTo check, " +
            "the isolation read, ReparentAsync with SecureExitCaller, the ancestor restamp and the after-refile reconcile. Every " +
            "ReparentAsync caller seen: " + string.Join("; ", calls.Select(c => $"{c.File}:{c.Line} ({c.Table ?? "table not set in the call"})")) +
            "\nProblems:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Guard_MustFire_ASeededDocumentReparentOutsideTheCore_IsReported()
    {
        var calls = CallsIn([
            ("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededDocumentWriter.cs", SeededDocumentWriter),
            ("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededMixedCaseDocumentWriter.cs", SeededMixedCaseDocumentWriter),
        ]);

        var problems = Problems(calls, []);

        Assert.True(problems.Count == 2 && problems.All(p => p.StartsWith("DOCUMENT re-file outside the core", StringComparison.Ordinal)),
            "must fire: a direct ReparentAsync for sprk_document outside the core, in any letter case (Dataverse logical " +
            "names are case-insensitive). Got: " + string.Join(" | ", problems));
    }

    [Fact]
    public void Guard_MustFire_AFifthGenericCaller_IsReported()
    {
        var calls = CallsIn([
            ("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededGenericWriter.cs", SeededGenericWriter),
            ("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededPrebuiltRequestWriter.cs", SeededPrebuiltRequestWriter),
        ]);

        var problems = Problems(calls, []);

        Assert.True(problems.Count == 2 && problems.All(p => p.StartsWith("NEW generic ReparentAsync caller", StringComparison.Ordinal)),
            "must fire: a variable table, and a request built outside the call, are new generic callers. Got: " + string.Join(" | ", problems));
        Assert.Contains(Problems(CallsIn([]), [new BaselineEntry("src/x.cs", 1, "r")]), p => p.StartsWith("STALE", StringComparison.Ordinal));
    }

    [Fact]
    public void Guard_MustNotFire_TheCoreAnotherTableAndAComment_ReportNothing()
    {
        var calls = CallsIn([
            (CoreFile, SeededDocumentWriter),
            ("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededCommunicationWriter.cs", SeededCommunicationWriter),
            ("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededComment.cs", SeededComment),
            ("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededGenericWriter.cs", SeededGenericWriter),
        ]);

        var problems = Problems(calls, [new BaselineEntry("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededGenericWriter.cs", 1, "r")]);

        Assert.True(calls.Count == 3, "the comment is not a call; the other three are. Seen: " + calls.Count);
        Assert.True(problems.Count == 0, "must not fire: the core, a literal non-document table, a comment, a listed generic caller. Got: " +
                                         string.Join(" | ", problems));
    }

    // ── seeded source ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<string> SeededDocumentWriter =
    [
        "var reparent = await _ownership.ReparentAsync(",
        "    new RecordReparent",
        "    {",
        "        EntityLogicalName = \"sprk_document\",",
        "        RecordId = id,",
        "        ParentChanges = Describe(changes, x => (x)),",
        "    },",
        "    token => Write(token), ct);",
    ];

    private static readonly IReadOnlyList<string> SeededMixedCaseDocumentWriter =
    [
        "await ownership.ReparentAsync(new RecordReparent { EntityLogicalName = \"Sprk_Document\", RecordId = id }, Write, ct);",
    ];

    private static readonly IReadOnlyList<string> SeededGenericWriter =
    [
        "var reparent = await ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table, RecordId = id }, Write, ct);",
    ];

    private static readonly IReadOnlyList<string> SeededPrebuiltRequestWriter =
    [
        "var request = new RecordReparent { EntityLogicalName = \"sprk_document\", RecordId = id };",
        "var reparent = await ownership.ReparentAsync(request, Write, ct);",
    ];

    private static readonly IReadOnlyList<string> SeededCommunicationWriter =
    [
        "var reparent = await ownership.ReparentAsync(",
        "    new RecordReparent { EntityLogicalName = \"sprk_communication\", RecordId = id }, Write, ct);",
    ];

    private static readonly IReadOnlyList<string> SeededComment =
    [
        "// a writer could call _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = \"sprk_document\" }) here",
        "/// <see cref=\"IRecordOwnershipResolver.ReparentAsync\"/>",
    ];
}
