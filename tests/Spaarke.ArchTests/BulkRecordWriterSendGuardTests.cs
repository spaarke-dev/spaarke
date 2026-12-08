using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 014 (invariant registry contract rev. 4.1 §2.8) — the onboarding bulk writer sends a chunk
/// only after the invariant registry has run on it.
/// </summary>
/// <remarks>
/// <para>The writer's table is the request's, so the child-create census and the task 061 registry scan cannot see its creates
/// (a computed table; <c>RecordOwnerAssignmentCensusTests.EveryComputedTableCreateIsInANamedFile</c>). What keeps the writer
/// honest is this guard plus its <c>OwnerSeam</c> entry: (1) every bulk send call sits in a member that takes a
/// <c>RegistryClearedChunk</c>; (2) a <c>RegistryClearedChunk</c> is constructed exactly once, in the member that calls
/// <c>_registry.EvaluateAsync(</c>, after that call; (3) the Create target (a one-argument <c>new Entity(</c>) is built only in
/// the owner seam <c>BuildCreateTarget</c>.</para>
/// <para>Known limit: the guard proves a send method HOLDS a cleared chunk, not that the rows it sends are that chunk's rows. The
/// send methods take the rows from the chunk's plan; a regression that sends other rows would be a unit-test failure
/// (BulkRecordWriterTests asserts what the registry saw against what was sent), not a guard failure. A target-typed construction
/// passed straight as an argument (<c>list.Add(new(chunk))</c>) is not seen; a variable or a return of the token type is.</para>
/// </remarks>
public class BulkRecordWriterSendGuardTests
{
    private const string WriterFile = "BulkRecordWriter.cs";

    [Fact(DisplayName = "Task 014: every bulk send in the onboarding writer is reached only after the registry ran on the chunk")]
    public void EveryBulkSendFollowsTheRegistry()
    {
        var path = SourceScan.ServerSourceFiles().Single(f => Path.GetFileName(f) == WriterFile);
        var problems = SendGuardProblems(SourceScan.CodeText(File.ReadAllLines(path)));

        Assert.True(problems.Count == 0,
            "The onboarding bulk writer can reach a Dataverse write without the invariant registry having run on the chunk "
            + "(invariant registry contract §2.8). Every send method must take a RegistryClearedChunk, and only the registry step "
            + "may create one, after its _registry.EvaluateAsync call:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "Task 014: send guard controls — a well-formed writer passes; each bypass fires")]
    public void SendGuardControls()
    {
        Assert.Empty(SendGuardProblems(WellFormed));                                                          // must not fire

        // Must fire: a send in a member that holds no cleared chunk.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "private async Task SendAsync(RegistryClearedChunk cleared, List<Entity> rows)",
                "private async Task SendAsync(ChunkPlan chunk, List<Entity> rows)")),
            p => p.Contains("CreateMultipleAsync") && p.Contains("SendAsync"));

        // Must fire: the token built before the registry call.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "        var decisions = await _registry.EvaluateAsync(table, rows, context, ct);\n        return new RegistryClearedChunk(chunk);",
                "        var token = new RegistryClearedChunk(chunk);\n        var decisions = await _registry.EvaluateAsync(table, rows, context, ct);\n        return token;")),
            p => p.Contains("before"));

        // Must fire: the token built in a member that does not call the registry.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "    private static Entity? BuildCreateTarget(Row row)",
                "    private RegistryClearedChunk Skip(ChunkPlan chunk) { return new RegistryClearedChunk(chunk); }\n    private static Entity? BuildCreateTarget(Row row)")),
            p => p.Contains("Skip"));

        // Must fire: a target-typed construction anywhere.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "    private static Entity? BuildCreateTarget(Row row)",
                "    private RegistryClearedChunk Skip(ChunkPlan chunk) => new(chunk);\n    private static Entity? BuildCreateTarget(Row row)")),
            p => p.Contains("target-typed"));

        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "        return new RegistryClearedChunk(chunk);",
                "        RegistryClearedChunk token = new(chunk);\n        return token;")),
            p => p.Contains("target-typed"));

        // Must fire: a Create target built outside the owner seam.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "        await _entities.CreateMultipleAsync(rows, ct);",
                "        rows.Add(new Entity(table));\n        await _entities.CreateMultipleAsync(rows, ct);")),
            p => p.Contains("BuildCreateTarget"));

        // Must fire: an upsert or an ExecuteMultiple in a member with no token.
        Assert.Contains(SendGuardProblems(WellFormed + "\n    private Task Other(List<Entity> rows) => _entities.UpsertMultipleAsync(rows, ct);"),
            p => p.Contains("UpsertMultipleAsync"));
        Assert.Contains(SendGuardProblems(WellFormed + "\n    private Task Other(List<OrganizationRequest> r) => _entities.ExecuteMultipleContinueOnErrorAsync(r, ct);"),
            p => p.Contains("ExecuteMultipleContinueOnErrorAsync"));
    }

    private const string WellFormed =
        "public sealed class Writer\n"
        + "{\n"
        + "    private async Task<RegistryClearedChunk> EvaluateChunkAsync(ChunkPlan chunk, CancellationToken ct)\n"
        + "    {\n"
        + "        var rows = chunk.Rows;\n"
        + "        var decisions = await _registry.EvaluateAsync(table, rows, context, ct);\n"
        + "        return new RegistryClearedChunk(chunk);\n"
        + "    }\n"
        + "    private async Task SendAsync(RegistryClearedChunk cleared, List<Entity> rows)\n"
        + "    {\n"
        + "        await _entities.CreateMultipleAsync(rows, ct);\n"
        + "        await _entities.ExecuteMultipleContinueOnErrorAsync(rows.Select(r => new UpdateRequest { Target = r }).ToList(), ct);\n"
        + "    }\n"
        + "    private static Entity? BuildCreateTarget(Row row)\n"
        + "    {\n"
        + "        var target = new Entity(row.Table);\n"
        + "        return target;\n"
        + "    }\n"
        + "    private sealed class RegistryClearedChunk(ChunkPlan chunk) { public ChunkPlan Chunk { get; } = chunk; }\n"
        + "}\n";

    private static readonly Regex Member = new(
        @"^[ \t]*(?:public|internal|private|protected)\b[^;=\n]*?\b(?<name>\w+)\s*(?:<[^>\n]*>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex Send = new(
        @"\b(?<call>CreateMultipleAsync|UpsertMultipleAsync|UpdateMultipleAsync|ExecuteMultipleContinueOnErrorAsync|ExecuteMultipleAsync)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex TokenConstruction = new(@"\bnew\s+RegistryClearedChunk\s*\(", RegexOptions.Compiled);

    /// <summary>A variable of the token type initialised target-typed (<c>RegistryClearedChunk t = new(chunk);</c>).</summary>
    private static readonly Regex TargetTypedTokenVariable = new(
        @"(?<![<\w])RegistryClearedChunk\??\s+\w+\s*=\s*new\s*\(", RegexOptions.Compiled);

    /// <summary>A target-typed return (<c>return new(chunk);</c>, <c>=> new(chunk)</c>) — a token when the member returns one.</summary>
    private static readonly Regex TargetTypedReturn = new(@"(?:\breturn|=>)\s*new\s*\(", RegexOptions.Compiled);

    private static readonly Regex RegistryCall = new(@"\b_registry\s*\.\s*EvaluateAsync\s*\(", RegexOptions.Compiled);

    private static readonly Regex CreateTarget = new(@"\bnew\s+(?:Microsoft\.Xrm\.Sdk\.)?Entity\s*\(\s*[^,()]+\)", RegexOptions.Compiled);

    private sealed record MemberSpan(string Name, int Start, int End, string Header, string Parameters);

    private static List<string> SendGuardProblems(string code)
    {
        var members = Members(code);
        MemberSpan? At(int index) => members.LastOrDefault(m => m.Start <= index && index < m.End);
        var problems = new List<string>();

        foreach (Match send in Send.Matches(code))
        {
            var member = At(send.Index);
            if (member is null || !member.Parameters.Contains("RegistryClearedChunk", StringComparison.Ordinal))
                problems.Add($"{send.Groups["call"].Value} in {member?.Name ?? "<no member>"} (line {SourceScan.LineOf(code, send.Index)}) takes no RegistryClearedChunk");
        }

        var typed = TargetTypedTokenVariable.Matches(code).Select(m => m.Index)
            .Concat(members
                .Where(m => m.Header.Contains("RegistryClearedChunk", StringComparison.Ordinal)
                            && !Regex.IsMatch(m.Header, @"\b(?:class|record|struct)\b"))
                .SelectMany(m => TargetTypedReturn.Matches(code[m.Start..m.End]).Select(r => m.Start + r.Index)));
        foreach (var index in typed)
            problems.Add($"a target-typed RegistryClearedChunk construction (line {SourceScan.LineOf(code, index)}) — use new RegistryClearedChunk( in the registry step");

        var tokens = TokenConstruction.Matches(code);
        if (tokens.Count != 1)
            problems.Add($"RegistryClearedChunk is constructed {tokens.Count} times; exactly once, in the registry step");

        foreach (Match token in tokens)
        {
            var member = At(token.Index);
            var body = member is null ? "" : code[member.Start..member.End];
            var registry = RegistryCall.Match(body);
            if (member is null || !registry.Success)
                problems.Add($"RegistryClearedChunk constructed in {member?.Name ?? "<no member>"}, which does not call _registry.EvaluateAsync");
            else if (member.Start + registry.Index > token.Index)
                problems.Add($"RegistryClearedChunk constructed in {member.Name} before its _registry.EvaluateAsync call");
        }

        foreach (Match create in CreateTarget.Matches(code))
        {
            var member = At(create.Index);
            if (member?.Name != "BuildCreateTarget")
                problems.Add($"a Create target (new Entity(table)) built in {member?.Name ?? "<no member>"} (line {SourceScan.LineOf(code, create.Index)}); only BuildCreateTarget, the owner seam, may build one");
        }

        return problems;
    }

    private static List<MemberSpan> Members(string code)
    {
        var declarations = Member.Matches(code).ToList();
        var spans = new List<MemberSpan>();
        for (var i = 0; i < declarations.Count; i++)
        {
            var d = declarations[i];
            var open = d.Index + d.Length - 1;
            var depth = 0;
            var close = open;
            for (; close < code.Length; close++)
            {
                if (code[close] == '(')
                    depth++;
                else if (code[close] == ')' && --depth == 0)
                    break;
            }

            var end = i + 1 < declarations.Count ? declarations[i + 1].Index : code.Length;
            spans.Add(new MemberSpan(d.Groups["name"].Value, d.Index, end, code[d.Index..open], code[open..Math.Min(close + 1, code.Length)]));
        }

        return spans;
    }
}
