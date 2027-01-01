using System.Text.RegularExpressions;
using Sprk.Bff.Api.Models;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The owner kind <see cref="OwnerWriteKind.SecureTeamRunRow"/> (spaarke-rules-engine-r1 task 405an; uac-r2 2026-12-26): a
/// <c>sprk_processingjob</c> row of a listed job type that is created, owned by the Secure Record owner team, outside RecordCreationService.
/// </summary>
/// <remarks>
/// <para><b>To add a line</b> (each line is reviewed by uac-r2 before it is merged), three entries: a <see cref="RunRowLine"/> in
/// <see cref="RunRowLines"/>; an <c>OwnerWriteEntry</c> of this kind for the same file and method; a <c>CensusEntry</c> for (file,
/// <c>sprk_processingjob</c>), <c>Waived</c> and <c>Permanent</c>, whose reason holds the line's own reason text. That census entry is the named
/// exception to RecordCreationService, and it is for the listed methods of the file only. <see cref="EverySecureTeamRunRowKeepsItsShape"/> checks
/// the three together.</para>
/// <para><b>Required of every line:</b></para>
/// <list type="bullet">
/// <item>the method builds one row, a <c>sprk_processingjob</c> row, with a fixed id (<c>new Entity(table, id)</c>), its owner and its job type in
/// the initializer of that row, and writes nothing else;</item>
/// <item>the job type is a <see cref="ProcessingJobType"/> value of the line's list, by its name;</item>
/// <item>the owner is the answer of one <c>SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync</c>, asked in the same method, bound by
/// <c>if (team is not { } owner) return …;</c> (or <c>throw</c>; or <c>answer.TeamId is not { } owner</c>), with no other source, and that refusal
/// comes before any write: with no team, or several, nothing is written;</item>
/// <item>every mention of the method in the server is a call from a caller of the list;</item>
/// <item>each method has a line of its own: another method of the same type that writes an owner needs its own entry, whatever its file;</item>
/// <item>the line says why the row is created outside RecordCreationService, in its own words;</item>
/// <item>a row that is found under the fixed id is used only when it is intact and of the same job type (proven by the tests of the code that
/// reads it).</item>
/// </list>
/// <para>The accepted spellings are deliberately few. The scan reads text, by file, like the rest of this census (KNOWN LIMITS there), so a listed
/// method needs a name of its own. That the rows of route 1 are sent with their change, and that a row of route 2 is created before its change, is
/// proven by the tests of the code that sends them.</para>
/// </remarks>
public partial class RecordOwnerAssignmentCensusTests
{
    /// <summary>The two routes outside RecordCreationService. A closed set: another one is a decision of uac-r2.</summary>
    private enum RunRowRoute
    {
        /// <summary>The method returns the create request and sends nothing; its callers ask for the team and hand it in. The line's reason names the
        /// transaction, for example "in the delete's own transaction".</summary>
        InTheTransactionOfTheChange,

        /// <summary>The one method of a store (a type), for all its callers, that creates the row by itself. It asks for the team, and takes the job type
        /// as a <see cref="ProcessingJobType"/>, which every caller names. A store has at most one such line (uac-r2, ruling R1). The line's reason names
        /// the change, for example "a row of the application's own store, created before the candidate it is about".</summary>
        AloneBeforeTheChange,
    }

    private sealed record RunRowCaller(string FileName, string Member);

    /// <param name="Member">The method that builds the row.</param>
    /// <param name="JobTypes">The job types it may write.</param>
    /// <param name="Callers">Every method that may call it.</param>
    /// <param name="Reason">Why the row is created outside RecordCreationService. Required.</param>
    private sealed record RunRowLine(
        string FileName, string Member, RunRowRoute Route, IReadOnlyList<ProcessingJobType> JobTypes, IReadOnlyList<RunRowCaller> Callers, string Reason);

    private static readonly IReadOnlyList<RunRowLine> RunRowLines = new[]
    {
        // spaarke-rules-engine-r1 tasks 500b and 405as: the store's one method, for its two callers. Who may ask those two: RunRowsAreOpenedFromTheirOnePlace.
        new RunRowLine("RunRecorder.Candidate.cs", "OpenSecureTeamRowAsync", RunRowRoute.AloneBeforeTheChange,
            [ProcessingJobType.RulesEvaluation],
            [new RunRowCaller("RunRecorder.Candidate.cs", "OpenCandidateAsync"), new RunRowCaller("RunRecorder.CloseFinish.cs", "OpenCloseFinishAsync")],
            "a row of the application's own store, created before what it is about"),
        // spaarke-rules-engine-r1 task 405an: the mark that a person deleted an Action, or the Action of a renewal period.
        new RunRowLine("RunRecorder.Deletion.cs", "DeletionMarkRequest", RunRowRoute.InTheTransactionOfTheChange,
            [ProcessingJobType.RulesEvaluation], [new RunRowCaller("ActionDeletion.cs", "PrepareAsync")], "in the delete's own transaction"),
        new RunRowLine("IpProcessingJobStore.cs", "KeepBeforeChangeAsync", RunRowRoute.AloneBeforeTheChange, [ProcessingJobType.IpFactsChanged],
            [new RunRowCaller("IpKeyFieldChange.ParentMove.cs", "RecordSecondChangeAsync")],
            "a row of the application's own store, the second change request of a parent change whose owner was not settled"),
        new RunRowLine("IpProcessingJobStore.cs", "RowForTransaction", RunRowRoute.InTheTransactionOfTheChange, [ProcessingJobType.IpFactsChanged],
            [new RunRowCaller("IpBaseDateChange.cs", "ChangeRowAsync")],
            "in the transaction of the change it is about"),
        // spaarke-ai-platform-consolidation-r1 task 063h: a workflow's run over documents, which has no parent record of its own.
        new RunRowLine("DurableRunStore.cs", "OpenDocumentRunRowAsync", RunRowRoute.AloneBeforeTheChange, [ProcessingJobType.IntakeRun],
            [new RunRowCaller("DurableRunStore.cs", "TryCreateDocumentRunAsync")],
            "a row of the application's own store, created before the run it records"),
    };

    private const string RunRowTable = "sprk_processingjob";

    private static readonly WrittenKey RunRowJobTypeKey = new(
        @"(?:\$@|@\$|\$|@)?""sprk_jobtype""",
        new Regex(@"const\s+string\s+(?<name>\w+)\s*=\s*""sprk_jobtype""\s*;", RegexOptions.Compiled));

    private static readonly Regex RunRowConstruction = new(@"\bnew\s+(?:Microsoft\.Xrm\.Sdk\.)?(?:DataverseEntity|Entity)\s*[({]", RegexOptions.Compiled);

    private static readonly Regex RunRowOwnerValue = new(@"^new\s+EntityReference\s*\(\s*""team""\s*,\s*(?<v>[A-Za-z_]\w*)\s*\)$", RegexOptions.Compiled);

    private static readonly Regex RunRowTypeValue = new(@"^new\s+OptionSetValue\s*\(\s*\(int\)\s*(?<v>[A-Za-z_][\w.]*)\s*\)$", RegexOptions.Compiled);

    private static readonly Regex RunRowTypeName = new(@"^(?:\w+\.)*ProcessingJobType\.(?<type>\w+)$", RegexOptions.Compiled);

    private static readonly Regex RunRowFreshId = new(@"\bGuid\s*\.\s*(?:NewGuid|CreateVersion7)\b", RegexOptions.Compiled);

    private static readonly Regex RunRowWriteCall = new(
        @"(?<!\b[Ss]tring)\.\s*(?:Create|Update|Upsert|Execute|Assign|Associate|Disassociate|Delete)\s*\("
        + @"|\b(?:Create|Update|Upsert|Execute|Assign|Associate|Disassociate|Delete|Save|Send|Store|Insert|Write|Post|Patch|Put)\w*Async\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex SecureTeamBinding = new(
        @"\bvar\s+(?:\(\s*(?<team>\w+)\s*,\s*\w+\s*\)|(?<answer>\w+))\s*=\s*await\s+SecureChildShareSynchronizer\s*\.\s*ResolveSecureOwnerTeamAsync\s*\(",
        RegexOptions.Compiled);

    [Fact(DisplayName = "Task 405an: a SecureTeamRunRow owner write is a listed method, job type and caller, and takes the Secure Record owner team")]
    public void EverySecureTeamRunRowKeepsItsShape()
    {
        var problems = RunRowListProblems(RunRowLines, Census, OwnerWrites).Concat(RunRowProblems(ServerFiles(), RunRowLines, OwnerWrites)).ToList();

        Assert.True(
            problems.Count == 0,
            "A processing-job row owned by the Secure Record owner team is not in the required shape (what is required, and how a line is added: the "
            + "remarks of RecordOwnerAssignmentCensusTests.SecureTeamRunRow.cs):\n" + string.Join("\n", problems));
    }

    /// <summary>The store's two methods that ask <c>OpenSecureTeamRowAsync</c> for a row, and the one place each is called from.</summary>
    private static readonly IReadOnlyList<(string Member, RunRowCaller Declared, RunRowCaller Caller)> RunRowOpeners =
    [
        ("OpenCandidateAsync", new("RunRecorder.Candidate.cs", "OpenCandidateAsync"), new("CandidateEventCreator.cs", "OpenEntryAsync")),
        ("OpenCloseFinishAsync", new("RunRecorder.CloseFinish.cs", "OpenCloseFinishAsync"), new("TaskRowCloseSource.cs", "StoreAsync")),
    ];

    private static IEnumerable<string> RunRowOpenerProblems(IReadOnlyDictionary<string, string> files)
    {
        foreach (var (member, declared, caller) in RunRowOpeners)
        {
            var mentions = files.SelectMany(file =>
            {
                var members = MemberDeclaration.Matches(file.Value).ToList();
                return Regex.Matches(file.Value, @"(?<!\w)" + Regex.Escape(member) + @"(?!\w)")
                    .Select(mention => (By: new RunRowCaller(file.Key, MemberNameAt(file.Value, members, mention.Index)),
                        IsCall: Regex.IsMatch(file.Value[(mention.Index + mention.Length)..], @"\A\s*\(")));
            }).ToList();
            if (mentions.Count(m => m.By == declared) != 1 || mentions.Count(m => m.By == caller) != 1 || mentions.Count != 2 || mentions.Any(m => !m.IsCall))
                yield return $"{member}: declared in {declared.FileName} and called once, by {caller.FileName}.{caller.Member}; found in "
                    + string.Join(", ", mentions.Select(m => $"{m.By.FileName}.{m.By.Member}{(m.IsCall ? "" : " (not a call)")}"));
        }
    }

    [Fact(DisplayName = "Tasks 500b and 405as: a row the store opens for the Secure Record owner team is asked for from its one place; another place, a second call and handing the method on are reported (must fire)")]
    public void RunRowsAreOpenedFromTheirOnePlace()
    {
        var files = ServerFiles();
        Assert.Empty(RunRowOpenerProblems(files));

        foreach (var (member, _, caller) in RunRowOpeners)
        {
            var stranger = new Dictionary<string, string>(files, StringComparer.Ordinal)
            {
                ["Stranger.cs"] = "internal sealed class Stranger\n{\n    internal Task Go(Guid id)\n    {\n        return _runs." + member + "(id);\n    }\n}",
            };
            Assert.Contains("Stranger.cs.Go", Assert.Single(RunRowOpenerProblems(stranger)), StringComparison.Ordinal);
            stranger["Stranger.cs"] = stranger["Stranger.cs"].Replace(member + "(id)", member);
            Assert.Contains("(not a call)", Assert.Single(RunRowOpenerProblems(stranger)), StringComparison.Ordinal);

            var gone = new Dictionary<string, string>(files, StringComparer.Ordinal) { [caller.FileName] = files[caller.FileName].Replace(member, "SomethingElse") };
            Assert.StartsWith(member, Assert.Single(RunRowOpenerProblems(gone)), StringComparison.Ordinal);
        }
    }

    /// <summary>The three entries of a line belong together.</summary>
    private static List<string> RunRowListProblems(
        IReadOnlyList<RunRowLine> lines, IEnumerable<CensusEntry> census, IEnumerable<OwnerWriteEntry> ownerWrites)
    {
        var problems = new List<string>();
        var writes = ownerWrites.Where(w => w.Kind == OwnerWriteKind.SecureTeamRunRow).ToList();
        foreach (var line in lines)
        {
            if (!writes.Any(w => w.FileName == line.FileName && w.Member == line.Member && w.Writes == 1))
                problems.Add($"{line.FileName}.{line.Member}: no owner-write entry of the kind, with one write");
            if (string.IsNullOrWhiteSpace(line.Reason))
                problems.Add($"{line.FileName}.{line.Member}: the line needs its reason");
            else if (!census.Any(e => e.FileName == line.FileName && e.Table == RunRowTable && e.Waiver == WaiverKind.Permanent
                                      && e.Reason.Contains(line.Reason, StringComparison.Ordinal)))
                problems.Add($"{line.FileName}.{line.Member}: no permanent census entry with the reason \"{line.Reason}\"");
        }

        problems.AddRange(writes
            .Where(w => !lines.Any(l => l.FileName == w.FileName && l.Member == w.Member))
            .Select(w => $"{w.FileName}.{w.Member}: an owner-write entry of the kind without its line"));
        return problems;
    }

    private static List<string> RunRowProblems(
        IReadOnlyDictionary<string, string> files, IReadOnlyList<RunRowLine> lines, IReadOnlyList<OwnerWriteEntry>? ownerWrites = null)
    {
        var problems = new List<string>();
        if (lines.Count == 0)
            return problems;

        problems.AddRange(SharedMethodProblems(files, lines));
        problems.AddRange(lines.GroupBy(l => (l.FileName, l.Member)).Where(g => g.Count() > 1).Select(g => $"{g.Key.FileName}.{g.Key.Member}: listed twice"));

        var ownerKeys = GlobalOwnerKeys(files);
        var typeKeys = GlobalKeys(files, RunRowJobTypeKey);
        var sites = ScanSiteIndexes(files, new[] { RunRowTable });
        foreach (var line in lines)
        {
            var created = sites.TryGetValue((line.FileName, RunRowTable), out var found) ? found : new List<int>();
            problems.AddRange(RunRowMethodProblems(files, line, created, ownerKeys, typeKeys).Select(p => $"{line.FileName}.{line.Member}: {p}"));
        }

        // The exception to RecordCreationService is for the listed methods: no other method of their files creates such a row.
        foreach (var file in lines.Select(l => l.FileName).Distinct().Where(f => files.ContainsKey(f) && sites.ContainsKey((f, RunRowTable))))
        {
            var members = MemberDeclaration.Matches(files[file]).ToList();
            problems.AddRange(sites[(file, RunRowTable)]
                .Select(index => MemberNameAt(files[file], members, index))
                .Where(member => !lines.Any(l => l.FileName == file && l.Member == member))
                .Select(member => $"{file}.{member}: creates a {RunRowTable} row and is not a line"));
        }

        // A line is for its method, never for its type: another owner write of the type is a line, or an owner write of another kind.
        var stores = lines.Select(l => TypeOfMember(files, l.FileName, l.Member)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var (file, code) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var members = MemberDeclaration.Matches(code).ToList();
            problems.AddRange(OwnerWritesIn(code, ownerKeys)
                .Where(write => TypeAt(code, write.Index) is { } type && stores.Contains(type))
                .Select(write => MemberNameAt(code, members, write.Index))
                .Distinct()
                .Where(member => !lines.Any(l => l.FileName == file && l.Member == member)
                                 && ownerWrites?.Any(w => w.Kind != OwnerWriteKind.SecureTeamRunRow && w.FileName == file && w.Member == member) != true)
                .Select(member => $"{file}.{member}: writes an owner in the type of a line and has no line of its own"));
        }

        return problems;
    }

    private static List<string> RunRowMethodProblems(
        IReadOnlyDictionary<string, string> files, RunRowLine line, IReadOnlyList<int> created, IReadOnlySet<string> ownerKeys, IReadOnlySet<string> typeKeys)
    {
        var problems = new List<string>();
        if (OnlyMember(files, line.FileName, line.Member) is not var (start, body))
            return ["not found, or declared more than once"];

        var rows = created.Where(i => i >= start && i < start + body.Length).ToList();
        if (rows.Count != 1 || RunRowConstruction.Matches(body).Count != 1)
            return [$"must build one row, a {RunRowTable} row that it creates"];

        var at = rows[0] - start;
        if (ArgumentsAt(body, body.IndexOf('(', at)) is not { } construction || construction.Args.Count != 2 || IsFreshIn(body, construction.Args[1]))
            return ["the row needs a fixed id: new Entity(table, id)"];

        var open = construction.Close + 1;
        while (open < body.Length && char.IsWhiteSpace(body[open]))
            open++;
        if (open >= body.Length || body[open] != '{')
            return ["the owner and the job type must be in the initializer of the row"];

        var close = MatchingClose(body, open);
        var owner = OnlyValueInside(OwnerWritesIn(body, ownerKeys), body, open, close);
        if (owner is null)
            problems.Add("the owner must be written once, in the initializer of the row that is created");
        var type = OnlyValueInside(KeyWritesIn(body, RunRowJobTypeKey, typeKeys), body, open, close);
        if (type is null)
            problems.Add("the job type must be written once, in the initializer of the row that is created");
        if (owner is null || type is null)
            return problems;

        var parameters = ParametersOf(body, line.Member);
        var ownerName = RunRowOwnerValue.Match(owner) is { Success: true } o ? o.Groups["v"].Value : null;
        var typeValue = RunRowTypeValue.Match(type) is { Success: true } t ? t.Groups["v"].Value : string.Empty;
        if (ownerName is null)
            problems.Add($"the owner must be new EntityReference(\"team\", <the team>), not `{owner}`");

        var alone = line.Route == RunRowRoute.AloneBeforeTheChange;
        var ownerParameter = -1;
        var typeParameter = -1;
        var usedTypes = new HashSet<string>(StringComparer.Ordinal);
        if (alone)
        {
            var writes = RunRowWriteCall.Matches(body);
            if (writes.Count != 1 || !Regex.IsMatch(writes[0].Value, @"\bCreate\w*Async") || Regex.IsMatch(body, @"\bnew\s+\w*Request\b"))
                problems.Add("must send one create, and nothing else");
            var (team, why) = SecureTeamOf(body);
            if (why is not null)
                problems.Add(why);
            else if (ownerName is not null && ownerName != team)
                problems.Add($"the owner is `{ownerName}`, not the team that was answered (`{team}`)");
            typeParameter = IndexOfParameter(parameters, typeValue, @"(?:\w+\.)*ProcessingJobType");
            if (typeParameter < 0 || TimesBound(body, typeValue) > 0)
                problems.Add($"the job type must be a parameter of type ProcessingJobType, not `{type}`");
        }
        else
        {
            if (!Regex.IsMatch(body, @"\bCreateRequest\s+" + Regex.Escape(line.Member) + @"\s*\(")
                || !Regex.IsMatch(body[..at], @"\bnew\s+CreateRequest\b[^;]*\bTarget\s*=\s*$"))
                problems.Add("must return the CreateRequest of the row");
            if (RunRowWriteCall.IsMatch(body) || Regex.IsMatch(body, @"\bawait\b|\b\w+Async\s*\("))
                problems.Add("must send nothing itself");
            ownerParameter = ownerName is null ? -1 : IndexOfParameter(parameters, ownerName, "Guid");
            if (ownerName is not null && (ownerParameter < 0 || TimesBound(body, ownerName) > 0))
                problems.Add($"the owner must be the caller's team, a parameter of type Guid without a default, not `{ownerName}`");
            Listed(typeValue);
        }

        // Every mention, in the whole server, is a call from a listed caller (the first one in the member is its own declaration).
        var declaredAt = start + Regex.Match(body, @"(?<!\w)" + Regex.Escape(line.Member) + @"(?!\w)").Index;
        foreach (var (file, code) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var members = MemberDeclaration.Matches(code).ToList();
            foreach (Match mention in Regex.Matches(code, @"(?<!\w)" + Regex.Escape(line.Member) + @"(?!\w)"))
            {
                var by = MemberNameAt(code, members, mention.Index);
                if (file == line.FileName && mention.Index == declaredAt)
                    continue;
                if (!line.Callers.Contains(new RunRowCaller(file, by)))
                    problems.Add($"{file}.{by} is not a caller of the list");
                else if (!Regex.IsMatch(code[(mention.Index + mention.Length)..Math.Min(code.Length, mention.Index + mention.Length + 40)], @"^\s*\("))
                    problems.Add($"{file}.{by} must call it, not hand it on");
            }
        }

        foreach (var caller in line.Callers)
        {
            var who = $"caller {caller.FileName}.{caller.Member}";
            if (OnlyMember(files, caller.FileName, caller.Member) is not var (_, calling))
            {
                problems.Add($"{who}: not found, or declared more than once");
                continue;
            }

            var calls = CallsOf(calling, line.Member).ToList();
            if (calls.Count == 0)
                problems.Add($"{who}: does not call it; remove it from the list");
            if (calls.SelectMany(c => c.Args).Any(a => IsFreshIn(calling, a)))
                problems.Add($"{who}: must pass a fixed id");

            if (alone)
            {
                foreach (var (_, args) in calls.Where(_ => typeParameter >= 0))
                    Listed(TeamArgument(args, typeValue, typeParameter) ?? string.Empty, who + ": ");
                continue;
            }

            var (team, why) = SecureTeamOf(calling);
            if (why is not null)
            {
                problems.Add($"{who}: {why}");
                continue;
            }

            foreach (var (_, args) in calls.Where(_ => ownerParameter >= 0))
            {
                var passed = TeamArgument(args, ownerName!, ownerParameter);
                if (passed != team)
                    problems.Add($"{who}: passes `{passed}`, not the team that was answered (`{team}`)");
            }
        }

        problems.AddRange(line.JobTypes.Where(listed => !usedTypes.Contains(listed.ToString())).Select(listed => $"no create writes the listed job type {listed}"));
        return problems;

        void Listed(string value, string who = "")
        {
            var name = RunRowTypeName.Match(value) is { Success: true } m ? m.Groups["type"].Value : null;
            if (name is not null && line.JobTypes.Any(listed => listed.ToString() == name))
                usedTypes.Add(name);
            else
                problems.Add($"{who}the job type must be a ProcessingJobType of the list, by its name, not `{value}`");
        }
    }

    /// <summary>
    /// The name that holds the Secure Record owner team in <paramref name="body"/>, or why there is none: the resolver is asked once, its answer is bound
    /// as it is, one refusal binds the team, neither name is bound again, and nothing is written before the refusal. (That the refusal leaves the
    /// method is the compiler's own check: the bound name is not assigned otherwise.)
    /// </summary>
    private static (string? Team, string? Problem) SecureTeamOf(string body)
    {
        const string Source = "the team must be the answer of one SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync, asked in this method and bound as it is";
        var asked = SecureTeamBinding.Matches(body);
        if (asked.Count != 1 || Regex.Matches(body, @"\bResolveSecureOwnerTeamAsync\b").Count != 1
            || ArgumentsAt(body, asked[0].Index + asked[0].Length - 1) is not { } call
            || !Regex.IsMatch(body[(call.Close + 1)..], @"^(?:\s*\.\s*ConfigureAwait\s*\(\s*false\s*\))?\s*;"))
            return (null, Source);

        var whole = asked[0].Groups["answer"].Success;
        var answer = asked[0].Groups[whole ? "answer" : "team"].Value;
        var refusals = Regex.Matches(body, @"\bif\s*\(\s*" + Regex.Escape(answer) + (whole ? @"\s*\.\s*TeamId" : string.Empty)
            + @"\s+is\s+not\s+\{\s*\}\s*(?<team>\w+)\s*(?:\|\|\s*\k<team>\s*==\s*Guid\.Empty\s*)?\)\s*(?:return\b|throw\b|\{)");
        if (refusals.Count != 1 || refusals[0].Index < call.Close)
            return (null, "without a team the method must be left: if (team is not { } owner) return …;");

        var team = refusals[0].Groups["team"].Value;
        if (TimesBound(body, answer) != 1 || TimesBound(body, team) != 0 || Regex.Matches(body, @"\{\s*\}\s*" + Regex.Escape(team) + @"\b").Count != 1)
            return (null, $"the team (`{answer}`, `{team}`) must have one source");

        return RunRowWriteCall.IsMatch(body[..refusals[0].Index]) ? (null, "nothing may be written before the team is known") : (team, null);
    }

    /// <summary>How often <paramref name="name"/> is assigned, declared or taken as a parameter inside the member: a plain or tuple assignment, an assignment to
    /// one of its fields, a typed declaration, <c>out</c> / <c>ref</c>, a lambda's parameter. The pattern <c>{ } name</c> and the text of a literal are not counted.</summary>
    private static int TimesBound(string body, string name)
    {
        var n = @"(?<![\w.])" + Regex.Escape(name) + @"\b";
        var inside = WithoutLiterals(body[Math.Max(0, body.IndexOf('{', StringComparison.Ordinal))..]);
        return Regex.Matches(inside,
            n + @"(?:\s*\.\s*\w+)?\s*(?:\?\?)?=(?!=)"
            + @"|\([^()=]*" + n + @"[^()=]*\)\s*=(?!=)"
            + @"|\b(?:out|ref)\s+" + n
            + @"|\b[A-Z]\w*\??\s+" + n).Count;
    }

    /// <summary>The code with each string and char literal replaced by a pair of quotes, so that a word of a log text is not read as a name.</summary>
    private static string WithoutLiterals(string code)
    {
        var kept = new System.Text.StringBuilder(code.Length);
        var i = 0;
        while (i < code.Length)
        {
            if (code[i] is '"' or '\'')
            {
                kept.Append("\"\"");
                i = SkipLiteral(code, i);
                continue;
            }

            kept.Append(code[i++]);
        }

        return kept.ToString();
    }

    private static bool IsFreshIn(string body, string expression)
        => RunRowFreshId.IsMatch(expression)
           || Regex.Matches(expression, @"(?<![\w.])[A-Za-z_]\w*").Any(name =>
               Regex.IsMatch(body, @"(?<![\w.])" + Regex.Escape(name.Value) + @"\s*=\s*[^;]*\bGuid\s*\.\s*(?:NewGuid|CreateVersion7)\b"));

    private static int IndexOfParameter(IReadOnlyList<(string Name, string Text)> parameters, string name, string type)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (Regex.IsMatch(parameters[i].Text, @"^\s*" + type + @"\s+" + Regex.Escape(name) + @"\s*$"))
                return i;
        }

        return -1;
    }

    /// <summary>The value of the one write, when there is one and it lies between the braces; null otherwise.</summary>
    private static string? OnlyValueInside(IEnumerable<(int Index, int ValueStart)> writes, string body, int open, int close)
        => writes.ToList() is [var only] && only.Index > open && only.Index < close
            ? body[only.ValueStart..ValueEnd(body, only.ValueStart).End].Trim()
            : null;

    /// <summary>The text of the member and where it starts, when the file declares the name once.</summary>
    private static (int Start, string Body)? OnlyMember(IReadOnlyDictionary<string, string> files, string fileName, string member)
    {
        if (CodeOf(files, fileName) is not { } code)
            return null;

        var members = MemberDeclaration.Matches(code).ToList();
        var declared = members.Where(d => MemberNameAt(code, members, d.Index) == member).ToList();
        if (declared.Count != 1 || MethodBody(code[declared[0].Index..], member) is not { } body)
            return null;

        return (code.IndexOf(body, declared[0].Index, StringComparison.Ordinal), body);
    }

    /// <summary>The type that declares the member (the parts of a partial type are one type); null when the member is not found.</summary>
    private static string? TypeOfMember(IReadOnlyDictionary<string, string> files, string fileName, string member)
        => OnlyMember(files, fileName, member) is var (start, _) ? TypeAt(files[fileName], start) : null;

    private static readonly Regex TypeWithBody = new(
        @"^[ \t]*(?:(?:public|internal|private|protected|sealed|static|abstract|partial|readonly|file)\s+)*(?:record\s+(?:class|struct)|class|record|struct|interface)\s+(?<type>[A-Za-z_]\w*)[^;{]*\{",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>The innermost type whose body holds <paramref name="index"/>.</summary>
    private static string? TypeAt(string code, int index)
        => TypeWithBody.Matches(code)
            .LastOrDefault(type => type.Index + type.Length <= index && BodyEnd(code, type.Index + type.Length - 1) > index)?.Groups["type"].Value;

    /// <summary>The index of the brace that closes the one at <paramref name="open"/>; string and char literals are skipped.</summary>
    private static int BodyEnd(string code, int open)
    {
        var depth = 0;
        var i = open;
        while (i < code.Length)
        {
            if (code[i] is '"' or '\'')
            {
                i = SkipLiteral(code, i);
                continue;
            }

            if (code[i] == '{')
                depth++;
            else if (code[i] == '}' && --depth == 0)
                return i;
            i++;
        }

        return code.Length;
    }

    // =============================================================================================
    // CONTROLS, on sample code
    // =============================================================================================

    private const string SampleRows = """
        internal static class SampleRows
        {
            internal const string RunTable = "sprk_processingjob";
            private const string JobTypeColumn = "sprk_jobtype";

            internal static CreateRequest SampleNoteRequest(Guid changeId, string text, Guid ownerTeam)
            {
                if (ownerTeam == Guid.Empty)
                    throw new ArgumentException("The owner team is required.", nameof(ownerTeam));
                return new CreateRequest
                {
                    Target = new Entity(RunTable, NoteIdOf(changeId))
                    {
                        [JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.Indexing),
                        ["sprk_result"] = text,
                        ["ownerid"] = new EntityReference("team", ownerTeam),
                    },
                };
            }
        }
        """;

    private const string SampleCaller = """
        internal sealed class SampleChange
        {
            internal async Task<IReadOnlyList<CreateRequest>?> PrepareAsync(Guid changeId, Guid spare, CancellationToken ct)
            {
                var (team, _) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_dataverse, _configuration, ct).ConfigureAwait(false);
                if (team is not { } owner || owner == Guid.Empty)
                    return null;
                return [SampleRows.SampleNoteRequest(changeId, text: "first", owner), SampleRows.SampleNoteRequest(changeId, "second", ownerTeam: owner)];
            }
        }
        """;

    private const string SampleStore = """
        internal sealed class SampleStore
        {
            internal async Task<bool> KeepSampleRowAsync(Guid rowId, ProcessingJobType jobType, CancellationToken ct)
            {
                var answer = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_dataverse, _configuration, ct).ConfigureAwait(false);
                if (answer.TeamId is not { } owner)
                {
                    _logger.LogWarning("No owner team ({Reason}).", answer.Refusal);
                    return false;
                }

                var row = new Entity("sprk_processingjob", rowId)
                {
                    ["sprk_jobtype"] = new OptionSetValue((int)jobType),
                    ["ownerid"] = new EntityReference("team", owner),
                };
                await _dataverse.CreateAsync(row, ct).ConfigureAwait(false);
                return true;
            }
        }
        """;

    private const string SampleStoreCaller = """
        internal sealed class SampleStoreCaller
        {
            internal async Task ApplyAsync(Guid changeId, CancellationToken ct)
            {
                if (!await _store.KeepSampleRowAsync(RowIdOf(changeId), ProcessingJobType.ShareLinks, ct).ConfigureAwait(false))
                    return;
                await ChangeAsync(changeId, ct).ConfigureAwait(false);
            }
        }
        """;

    private static readonly RunRowLine SampleNoteLine = new("SampleRows.cs", "SampleNoteRequest", RunRowRoute.InTheTransactionOfTheChange,
        [ProcessingJobType.Indexing], [new RunRowCaller("SampleChange.cs", "PrepareAsync")], "in the change's own transaction");

    private static readonly RunRowLine SampleStoreLine = new("SampleStore.cs", "KeepSampleRowAsync", RunRowRoute.AloneBeforeTheChange,
        [ProcessingJobType.ShareLinks], [new RunRowCaller("SampleStoreCaller.cs", "ApplyAsync")],
        "a row of the application's own store, created before the change it is about");

    private static Dictionary<string, string> SampleRunRowFiles(string file = "", string old = "", string @new = "")
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SampleRows.cs"] = SampleRows,
            ["SampleChange.cs"] = SampleCaller,
            ["SampleStore.cs"] = SampleStore,
            ["SampleStoreCaller.cs"] = SampleStoreCaller,
        };
        if (file.Length > 0)
        {
            var source = files.GetValueOrDefault(file, string.Empty).Replace("\r\n", "\n");
            old = old.Replace("\r\n", "\n");
            Assert.True(source.Length == 0 || source.Contains(old, StringComparison.Ordinal), $"the sample {file} has no `{old}`");
            files[file] = source.Length == 0 ? @new : source.Replace(old, @new);
        }

        return files.ToDictionary(f => f.Key, f => SourceScan.CodeText(f.Value.Replace("\r\n", "\n").Split('\n')), StringComparer.Ordinal);
    }

    [Fact(DisplayName = "Task 405an: control — a correct SecureTeamRunRow of each route passes (must not fire)")]
    public void SecureTeamRunRow_CorrectSamplesPass()
    {
        Assert.Empty(RunRowProblems(SampleRunRowFiles(), [SampleNoteLine, SampleStoreLine]));
        // The words "No owner" of the store's log text are text, not a declaration of the name (they were read as one before the literals were left out).
        Assert.Contains("\"No owner team", SampleStore, StringComparison.Ordinal);
        // The other spelling of the same answer, in the other route, and a refusal by throw.
        var tuple = SampleRunRowFiles("SampleStore.cs", "var answer = await", "var (team, reason) = await");
        tuple["SampleStore.cs"] = tuple["SampleStore.cs"].Replace("answer.TeamId", "team").Replace("answer.Refusal", "reason");
        Assert.Empty(RunRowProblems(tuple, [SampleNoteLine, SampleStoreLine]));
        Assert.Empty(RunRowProblems(
            SampleRunRowFiles("SampleChange.cs", "return null;", "throw new InvalidOperationException(\"No owner team.\");"), [SampleNoteLine, SampleStoreLine]));
    }

    [Theory(DisplayName = "Task 405an: control — each departure from the required shape is reported (must fire)")]
    // Route 1, the caller's team.
    [InlineData("SampleChange.cs", "\"first\", owner)", "\"first\", spare)", "passes `spare`, not the team")]
    [InlineData("SampleChange.cs", "ownerTeam: owner)", "ownerTeam: spare)", "passes `spare`, not the team")]
    [InlineData("SampleChange.cs", "\"first\", owner)", "\"first\", team ?? spare)", "passes `team ?? spare`, not the team")]
    [InlineData("SampleChange.cs", ".ConfigureAwait(false);", ".ConfigureAwait(false) ?? spare;", "asked in this method and bound as it is")]
    [InlineData("SampleChange.cs", "if (team is not { } owner || owner == Guid.Empty)\n            return null;", "var owner = team ?? spare;", "the method must be left")]
    [InlineData("SampleChange.cs", "return [", "owner = spare;\n        return [", "must have one source")]
    [InlineData("SampleChange.cs", "if (team is not", "team ??= spare;\n        if (team is not", "must have one source")]
    [InlineData("SampleChange.cs", "if (team is not", "(team, _) = await OtherAsync(ct);\n        if (team is not", "must have one source")]
    [InlineData("SampleChange.cs", "SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync", "OtherTeams.ResolveSecureOwnerTeamAsync", "asked in this method and bound as it is")]
    [InlineData("SampleChange.cs", "if (team is not", "await _dataverse.UpdateAsync(first, ct);\n        if (team is not", "nothing may be written before the team is known")]
    [InlineData("SampleChange.cs", "SampleNoteRequest(changeId, text", "SampleNoteRequest(Guid.NewGuid(), text", "must pass a fixed id")]
    // Route 1, who calls.
    [InlineData("Stranger.cs", "", "internal sealed class Stranger\n{\n    internal object Make(Guid t) => SampleRows.SampleNoteRequest(t, \"x\", t);\n}", "Stranger.cs.Make is not a caller of the list")]
    [InlineData("SampleChange.cs", "return [", "Func<Guid, string, Guid, CreateRequest> make = SampleRows.SampleNoteRequest;\n        return [", "must call it, not hand it on")]
    // Route 1, the method.
    [InlineData("SampleRows.cs", "ProcessingJobType.Indexing", "ProcessingJobType.EmailSave", "a ProcessingJobType of the list, by its name, not `ProcessingJobType.EmailSave`")]
    [InlineData("SampleRows.cs", "(int)ProcessingJobType.Indexing", "5", "a ProcessingJobType of the list")]
    [InlineData("SampleRows.cs", "new Entity(RunTable,", "new Entity(\"sprk_event\",", "a sprk_processingjob row that it creates")]
    [InlineData("SampleRows.cs", "NoteIdOf(changeId)", "Guid.NewGuid()", "needs a fixed id")]
    [InlineData("SampleRows.cs", "new Entity(RunTable, NoteIdOf(changeId))", "new Entity(RunTable)", "needs a fixed id")]
    [InlineData("SampleRows.cs", "Guid ownerTeam)", "Guid ownerTeam = default)", "a parameter of type Guid without a default")]
    [InlineData("SampleRows.cs", "return new CreateRequest", "ownerTeam = SpareTeam;\n        return new CreateRequest", "a parameter of type Guid without a default")]
    [InlineData("SampleRows.cs", "EntityReference(\"team\", ownerTeam)", "EntityReference(\"systemuser\", ownerTeam)", "the owner must be new EntityReference(\"team\"")]
    [InlineData("SampleRows.cs", "return new CreateRequest", "_dataverse.Create(null);\n        return new CreateRequest", "must send nothing itself")]
    [InlineData("SampleRows.cs", "static CreateRequest SampleNoteRequest", "static OrganizationRequest SampleNoteRequest", "must return the CreateRequest of the row")]
    [InlineData("SampleRows.cs", "internal const string RunTable", "internal static void Other(Guid id) { _dataverse.Create(new Entity(RunTable, id)); }\n    internal const string RunTable", "SampleRows.cs.Other: creates a sprk_processingjob row and is not a line")]
    // Route 2: the job type as a plain number, at the call and in the method; the owner in a later update; the team; one create only.
    [InlineData("SampleStoreCaller.cs", "ProcessingJobType.ShareLinks", "(ProcessingJobType)2", "a ProcessingJobType of the list, by its name, not `(ProcessingJobType)2`")]
    [InlineData("SampleStoreCaller.cs", "ProcessingJobType.ShareLinks", "ProcessingJobType.EmailSave", "a ProcessingJobType of the list")]
    [InlineData("SampleStore.cs", "ProcessingJobType jobType", "int jobType", "a parameter of type ProcessingJobType")]
    [InlineData("SampleStore.cs", "(int)jobType", "2", "a parameter of type ProcessingJobType")]
    [InlineData("SampleStore.cs", "            [\"ownerid\"] = new EntityReference(\"team\", owner),\n        };\n        await _dataverse.CreateAsync(row, ct).ConfigureAwait(false);",
        "        };\n        await _dataverse.CreateAsync(row, ct).ConfigureAwait(false);\n        row[\"ownerid\"] = new EntityReference(\"team\", owner);\n        await _dataverse.UpdateAsync(row, ct).ConfigureAwait(false);",
        "the owner must be written once, in the initializer")]
    [InlineData("SampleStore.cs", "return true;", "await _dataverse.UpdateAsync(row, ct);\n        return true;", "must send one create, and nothing else")]
    [InlineData("SampleStore.cs", "EntityReference(\"team\", owner)", "EntityReference(\"team\", spare)", "the owner is `spare`, not the team that was answered")]
    [InlineData("SampleStore.cs", "answer.TeamId is not { } owner", "(answer.TeamId ?? spare) is not { } owner", "the method must be left")]
    [InlineData("SampleStore.cs", "var answer =", "await _dataverse.CreateAsync(first, ct);\n        var answer =", "nothing may be written before the team is known")]
    [InlineData("SampleStore.cs", "if (answer.TeamId is not", "answer.TeamId ??= Guid.Empty;\n        if (answer.TeamId is not", "must have one source")]
    [InlineData("SampleStore.cs", "if (answer.TeamId is not", "answer.TeamId = SpareTeam;\n        if (answer.TeamId is not", "must have one source")]
    [InlineData("SampleStore.cs", "if (answer.TeamId is not", "(answer.TeamId, _) = await OtherAsync(ct);\n        if (answer.TeamId is not", "must have one source")]
    [InlineData("SampleStore.cs", "if (answer.TeamId is not", "Fill(ref answer.TeamId);\n        if (answer.TeamId is not", "must have one source")]
    [InlineData("SampleStore.cs", "var row = new", "_logger.LogWarning(\"No owner = {A}.\", 1); owner = SpareTeam;\n        var row = new", "must have one source")]
    [InlineData("SampleStoreCaller.cs", "RowIdOf(changeId)", "Guid.NewGuid()", "must pass a fixed id")]
    [InlineData("Stranger.cs", "", "internal sealed class Stranger\n{\n    internal Task Go(Guid t) => _store.KeepSampleRowAsync(t, ProcessingJobType.ShareLinks, default);\n}", "Stranger.cs.Go is not a caller of the list")]
    public void SecureTeamRunRow_EachDepartureFires(string file, string old, string @new, string expected)
    {
        var problems = RunRowProblems(SampleRunRowFiles(file, old, @new), [SampleNoteLine, SampleStoreLine]);

        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    /// <summary>
    /// How many methods may create these rows alone: ONE of each store, for all its callers (uac-r2, ruling R1). A store is a type; the parts of a
    /// partial type are one. The number is decided here and nowhere else; its control is the test below.
    /// </summary>
    private static IEnumerable<string> SharedMethodProblems(IReadOnlyDictionary<string, string> files, IReadOnlyList<RunRowLine> lines)
        => lines
            .Where(l => l.Route == RunRowRoute.AloneBeforeTheChange)
            .Select(l => (l.Member, Store: TypeOfMember(files, l.FileName, l.Member)))
            .Where(l => l.Store is not null)
            .GroupBy(l => l.Store, StringComparer.Ordinal)
            .Where(store => store.Count() > 1)
            .Select(store => $"{store.Key}: one method of a store creates these rows alone; the list has {string.Join(" and ", store.Select(l => l.Member))}");

    [Fact(DisplayName = "Task 405an: control — a second method of a store that creates these rows alone is reported (must fire); one method each in two stores is not")]
    public void SecureTeamRunRow_OneMethodOfAStore()
    {
        // Two stores with one line each: must not fire.
        var files = SampleRunRowFiles();
        files["SecondStore.cs"] = files["SampleStore.cs"].Replace("SampleStore", "SecondStore").Replace("KeepSampleRowAsync", "KeepSecondRowAsync");
        files["SecondCaller.cs"] = files["SampleStoreCaller.cs"].Replace("KeepSampleRowAsync", "KeepSecondRowAsync");
        var second = SampleStoreLine with { FileName = "SecondStore.cs", Member = "KeepSecondRowAsync", Callers = [new RunRowCaller("SecondCaller.cs", "ApplyAsync")] };
        Assert.Empty(RunRowProblems(files, [SampleStoreLine, second]));

        // The second method in another part of the same store, with a line of its own: must fire.
        var parts = new Dictionary<string, string>(files, StringComparer.Ordinal) { ["SecondStore.cs"] = files["SecondStore.cs"].Replace("class SecondStore", "partial class SampleStore") };
        Assert.Equal(
            "SampleStore: one method of a store creates these rows alone; the list has KeepSampleRowAsync and KeepSecondRowAsync",
            Assert.Single(RunRowProblems(parts, [SampleStoreLine, second])));
    }

    [Fact(DisplayName = "Task 405an: control — a method without a line, a line without its reason or entries and a stale line are reported (must fire)")]
    public void SecureTeamRunRow_TheListItself()
    {
        var files = SampleRunRowFiles();

        // A second method of a listed type that sets this owner without a line of its own, in the same file or in another part: must fire. The
        // same method listed as another kind of owner write, or in a type that has no line: must not fire here.
        const string Unlisted = """
            internal sealed partial class SampleStore
            {
                private sealed record Kept(Guid Id);

                internal async Task<bool> KeepAnotherRowAsync(Guid rowId, CancellationToken ct)
                {
                    var (team, _) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_dataverse, _configuration, ct).ConfigureAwait(false);
                    if (team is not { } owner)
                        return false;
                    await _dataverse.CreateAsync(new Entity("sprk_processingjob", rowId) { ["ownerid"] = new EntityReference("team", owner) }, ct).ConfigureAwait(false);
                    return true;
                }
            }
            """;
        const string NoLine = "SampleStore.Part.cs.KeepAnotherRowAsync: writes an owner in the type of a line and has no line of its own";
        var part = SampleRunRowFiles("SampleStore.Part.cs", string.Empty, Unlisted);
        Assert.Equal(NoLine, Assert.Single(RunRowProblems(part, [SampleStoreLine])));
        Assert.Contains("UNLISTED owner write in SampleStore.Part.cs.KeepAnotherRowAsync", string.Join("\n", WriteCensusProblems(ScanOwnerWrites(part), [], "owner write")), StringComparison.Ordinal);
        Assert.Contains(
            RunRowProblems(SampleRunRowFiles("SampleStore.cs", "internal async Task<bool> KeepSampleRowAsync",
                "internal void Own(Entity row, Guid spare) { row[\"ownerid\"] = new EntityReference(\"team\", spare); }\n    internal async Task<bool> KeepSampleRowAsync"), [SampleStoreLine]),
            p => p == "SampleStore.cs.Own: writes an owner in the type of a line and has no line of its own");
        Assert.Empty(RunRowProblems(part, [SampleStoreLine], [new OwnerWriteEntry("SampleStore.Part.cs", "KeepAnotherRowAsync", 1, OwnerWriteKind.Routed, "sample")]));
        Assert.Contains(NoLine, RunRowProblems(part, [SampleStoreLine], [new OwnerWriteEntry("SampleStore.Part.cs", "KeepAnotherRowAsync", 1, OwnerWriteKind.SecureTeamRunRow, "sample")]));
        Assert.Empty(RunRowProblems(SampleRunRowFiles("SampleStore.Part.cs", string.Empty, Unlisted.Replace("class SampleStore", "class OtherStore")), [SampleStoreLine]));

        // A second method in the same file that creates such a row and is no line.
        var beside = SampleRunRowFiles("SampleStore.cs", "internal async Task<bool> KeepSampleRowAsync",
            "internal Task Other(Guid id) => _dataverse.CreateAsync(new Entity(\"sprk_processingjob\", id));\n    internal async Task<bool> KeepSampleRowAsync");
        Assert.Contains(RunRowProblems(beside, [SampleStoreLine]), p => p.Contains("SampleStore.cs.Other: creates", StringComparison.Ordinal));

        // A stale line: a method, a caller, a job type that is not there.
        Assert.Contains(RunRowProblems(files, [SampleNoteLine with { Member = "Gone" }]), p => p.Contains("not found", StringComparison.Ordinal));
        Assert.Contains(
            RunRowProblems(files, [SampleNoteLine with { Callers = [.. SampleNoteLine.Callers, new RunRowCaller("SampleStoreCaller.cs", "ApplyAsync")] }]),
            p => p.Contains("does not call it", StringComparison.Ordinal));
        Assert.Contains(
            RunRowProblems(files, [SampleNoteLine with { JobTypes = [ProcessingJobType.Indexing, ProcessingJobType.EmailSave] }]),
            p => p.Contains("no create writes the listed job type EmailSave", StringComparison.Ordinal));

        // The three entries belong together, and the census entry holds the line's own reason, which is required.
        var write = new OwnerWriteEntry("SampleRows.cs", "SampleNoteRequest", 1, OwnerWriteKind.SecureTeamRunRow, "sample");
        CensusEntry Entry(string reason, WaiverKind waiver = WaiverKind.Permanent)
            => new("SampleRows.cs", RunRowTable, 1, Disposition.Waived, "sample: " + reason, waiver);
        Assert.Empty(RunRowListProblems([SampleNoteLine], [Entry(SampleNoteLine.Reason)], [write]));
        Assert.Contains("needs its reason", Assert.Single(RunRowListProblems([SampleNoteLine with { Reason = " " }], [Entry(" ")], [write])), StringComparison.Ordinal);
        Assert.Contains("no permanent census entry", Assert.Single(RunRowListProblems([SampleNoteLine], [Entry(SampleStoreLine.Reason)], [write])), StringComparison.Ordinal);
        Assert.Contains("no permanent census entry", Assert.Single(RunRowListProblems([SampleNoteLine], [Entry(SampleNoteLine.Reason, WaiverKind.Pending)], [write])), StringComparison.Ordinal);
        Assert.Contains("no owner-write entry", Assert.Single(RunRowListProblems([SampleNoteLine], [Entry(SampleNoteLine.Reason)], [])), StringComparison.Ordinal);
        Assert.Contains("without its line", Assert.Single(RunRowListProblems([], [], [write])), StringComparison.Ordinal);
    }
}
