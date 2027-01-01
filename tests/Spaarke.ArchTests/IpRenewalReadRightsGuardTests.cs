using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: a route or tool for a person that reads renewal rows (<c>sprk_iprenewal</c>) follows that person's rights on them, by the one object
/// that asks (<c>IpRenewalReadRights</c>). Every server file that reads the rows, or takes a reader of them, is in one of two lists: <see cref="ForAPerson"/>, or
/// <see cref="Exceptions"/> with why it is not a person's. A member of a type for a person that others can call, and that reaches a renewal row itself or through a private member,
/// asks first, and gives the refusal it gets. A type that judges the rows as the application (<see cref="AnswersAfter"/>) asks before it makes its answer.
/// Enforced by: this source scan of <c>src/server</c>, with must-fire controls (a reader that is not listed, by each way to read; an exception that no longer
/// reads; a member that does not ask, asks after, does not use the refusal, or reaches a row through another member) and must-not-fire controls (the question first, a comment, the access
/// check's lookup, a table name alone). Not covered: reflection, a table name built at run time, and which answer a route gives to a no (its tests).
/// </summary>
public sealed class IpRenewalReadRightsGuardTests
{
    /// <summary>The types that read renewal rows for a person, and their files.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ForAPerson = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["IpFactSource"] = ["Services/Ip/IpFactSource.cs"],
        ["IpRenewalByHand"] = ["Services/Ip/IpRenewalByHand.cs", "Services/Ip/IpRenewalByHand.Close.cs", "Services/Ip/IpRenewalByHand.Mistake.cs", "Services/Ip/IpRenewalByHand.Decision.cs"],
        ["IpStageChange"] = ["Services/Ip/IpStageChange.cs", "Services/Ip/IpStageChange.Reinstatement.cs"],
        ["IpUnfinishedList"] = ["Services/Ip/IpUnfinishedList.cs"],
    };

    /// <summary>The types for a person that judge the rows as the application and then show what the person's rights allow, and the member that makes their answer: the
    /// question comes before that one.</summary>
    private static readonly IReadOnlyDictionary<string, Regex> AnswersAfter = new Dictionary<string, Regex>(StringComparer.Ordinal)
    {
        ["IpUnfinishedList"] = new(@"\bAnswerOf\s*\(", RegexOptions.CultureInvariant),
    };

    private const string Engine = "the rules engine's own work, as the application";

    /// <summary>The other files that read renewal rows or take a reader of them, and why they do not ask.</summary>
    private static readonly IReadOnlyDictionary<string, string> Exceptions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Spaarke.Rules.Data/IpRenewalHistorySource.cs"] = "the reads themselves; their callers are listed here",
        ["Spaarke.Rules.Data/IpFactPageReader.cs"] = "a page of rights for a background run, as the application (task 414c): rights found ordinary only, and it answers no person",
        ["Services/Ip/Renewals/IpRenewalReadRights.cs"] = "the object that asks: it reads which rows a right has, and nothing else of them",
        ["Services/Ip/Renewals/IpRenewalPeriodWriter.cs"] = "W3, background: the application's own rows",
        ["Services/Ip/Renewals/IpRenewalDecisionWriter.cs"] = "W5: its person's entries take the question about Write, and its look has pinned callers (IpRenewalDecisionWriterCallerGuardTests)",
        ["Services/Ip/Renewals/IpRenewalDecisionWriter.Look.cs"] = "W5's look, the same",
        ["Services/Ip/IpClosedByMistakeReader.cs"] = "a reader; the files that take it are listed here",
        ["Api/Ip/IpEndpoints.cs"] = "hands the reader to the reinstatement routes (IpStageChange)",
        ["Api/Ip/IpAdminEndpoints.cs"] = "hands the reader to the administrators' list (IpUnfinishedList)",
        ["Infrastructure/DI/IpModule.cs"] = "registration",
        ["Infrastructure/DI/RulesModule.IpIntegration.cs"] = "registration",
        ["Services/Rules/Closures/ClosureService.Renewal.cs"] = "closing a renewal Task follows the caller's rights on the renewal rows, in the rules engine's own change",
        ["Services/Rules/Evaluation/RenewalInputsReader.cs"] = Engine,
        ["Services/Rules/Execution/Core/RenewalRightGuard.cs"] = Engine,
        ["Services/Rules/Execution/Outcomes/Ip/IpRenewalCompletionIntake.cs"] = Engine,
        ["Services/Rules/Execution/Outcomes/Ip/IpRenewalRowReader.cs"] = Engine,
        ["Services/Rules/Execution/Outcomes/Ip/RaiseRenewalHandler.cs"] = Engine,
        ["Services/Rules/Execution/Outcomes/Ip/RenewalMistakeStatements.cs"] = Engine,
        ["Services/Rules/Execution/Outcomes/Ip/CorrectedCompletionActions.cs"] = "the timeline's mark, and only the mark",
        ["Services/Rules/Sweeps/RenewalCheck/RenewalCheckReader.cs"] = "the daily renewal check, a background job (task 405l): ids, codes, dates and counts into its own table, answered to nobody",
    };

    /// <summary>A read of the rows, or a reader of them. The access check's lookup (<c>ReadRightOfAsync</c>) gives the right's id and nothing of the row.</summary>
    private static readonly Regex Reads = new(
        @"\bIpRenewalHistorySource\s*\.\s*Read(?:Rows|RowsAt|Row)Async\b"
        + @"|\busing\s+static\s+[\w.:]*\bIpRenewalHistorySource\s*;|\busing\s+@?\w+\s*=\s*[\w.:]*\b(?:IpRenewalHistorySource|IpClosedByMistakeReader|IpRenewalRowReader)\s*;"
        + @"|\bIpRenewalRowReader\s*\.\s*Read\w+"
        + @"|\bIpClosedByMistakeReader\b(?!\s*\.)"
        + @"|\bIpRenewalLook\b"
        + @"|\b(?:QueryExpression|QueryByAttribute|Retrieve\w*)\s*(?:<[^<>()]*>\s*)?\(\s*(?:\w+\s*:\s*)?(?:IpRenewal\w+\s*\.\s*Table\b|""sprk_iprenewal"")"
        + @"|\bEntityName\s*=\s*(?:IpRenewal\w+\s*\.\s*Table\b|""sprk_iprenewal"")"
        + @"|""[^""\n]*\bsprk_iprenewals[(?/]"
        + @"|\bentity\s+name\s*=\s*[\\'""]+sprk_iprenewal\b",
        RegexOptions.CultureInvariant);

    /// <summary>In a type for a person: what reads a row or a statement about one.</summary>
    private static readonly Regex Reader = new(
        Reads + @"|\bLookAsync\b|\b_?mistakes\s*\.\s*Read\w*", RegexOptions.CultureInvariant);

    /// <summary>The question: the object's whole answer for a route, the member of a route's type that asks it, with its refusal returned, or the table's question of the
    /// fact document.</summary>
    private static readonly Regex Asks = new(
        @"\.\s*HeldAsync\s*\("
        + @"|\bif\s*\(\s*await\s+RenewalsRefusalAsync\s*\([^;{}]*\bis\s*\{\s*\}\s*(?<no>\w+)\s*\)\s*return\b[^;]*\b\k<no>\b"
        + @"|\bRenewals\s*\.\s*Table\s*\.\s*GetAsync\s*\(",
        RegexOptions.CultureInvariant);

    /// <summary>A member of a type, at the first level.</summary>
    private static readonly Regex Member = new(
        @"^    (?<access>public|internal|protected|private)\b(?<head>[^;={}]*?)\b(?<name>\w+)\s*(?:<[^<>()]*>\s*)?\(", RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static string PathOf(string file) => file.Replace('\\', '/');

    private static bool Is(string path, string listed) => path.EndsWith("/" + listed, StringComparison.Ordinal);

    /// <summary>The files in <paramref name="code"/> (path to comment-free code) that read renewal rows and are in no list, and the listed ones that no longer do.</summary>
    internal static List<string> ListProblems(IReadOnlyDictionary<string, string> code, IEnumerable<string> forAPerson, IEnumerable<string> exceptions)
    {
        var (person, others) = (forAPerson.ToList(), exceptions.ToList());
        var reading = code.Where(c => Reads.IsMatch(c.Value)).Select(c => PathOf(c.Key)).ToList();
        return
        [
            .. reading.Where(path => !person.Concat(others).Any(listed => Is(path, listed)))
                .Select(path => $"{path} reads renewal rows and is not listed: ask IpRenewalReadRights first and list its type under ForAPerson, or list it with why it is not a person's"),
            .. others.Where(listed => !reading.Any(path => Is(path, listed))).Select(listed => $"{listed} no longer reads renewal rows: take it off the list"),
        ];
    }

    /// <summary>The members of one type (its files' code) that others can call and that reach a renewal row, or what <paramref name="answer"/> says instead, without
    /// asking first.</summary>
    internal static List<string> OrderProblems(string type, IEnumerable<string> files, Regex? answer = null)
    {
        var members = files.SelectMany(MembersOf).ToList();
        var reaches = new HashSet<string>(StringComparer.Ordinal);
        List<(string Access, string Name, string Body)> found;
        int before;
        do
        {
            before = reaches.Count;
            var through = reaches.Count == 0 ? null : new Regex($@"\b(?:{string.Join('|', reaches)})\b", RegexOptions.CultureInvariant);
            found = members.Where(m => !AsksFirst(m.Body, answer ?? Reader, through)).ToList();
            reaches.UnionWith(found.Select(m => m.Name));
        }
        while (reaches.Count > before);

        return found.Where(m => m.Access != "private").Select(m => $"{type}.{m.Name} reaches a renewal row, or gives its answer, before it asks IpRenewalReadRights and uses what it says").ToList();
    }

    /// <summary>True also for a member that reaches no row.</summary>
    private static bool AsksFirst(string body, Regex reader, Regex? through)
    {
        var first = new[] { reader.Match(body), through?.Match(body) }.Where(m => m is { Success: true }).Select(m => m!.Index).DefaultIfEmpty(-1).Min();
        return first < 0 || Asks.Match(body) is { Success: true } asked && asked.Index < first;
    }

    /// <summary>Each member with its text from after its parameters' opening to the next member. A parameter of a reader's type is no read.</summary>
    private static IEnumerable<(string Access, string Name, string Body)> MembersOf(string code)
    {
        var starts = Member.Matches(code);
        for (var i = 0; i < starts.Count; i++)
        {
            var (from, to) = (starts[i].Index + starts[i].Length, i + 1 < starts.Count ? starts[i + 1].Index : code.Length);
            yield return (starts[i].Groups["access"].Value, starts[i].Groups["name"].Value, code[AfterParameters(code, from, to)..to]);
        }
    }

    private static int AfterParameters(string code, int from, int to)
    {
        var depth = 1;
        for (var i = from; i < to; i++)
        {
            if (code[i] == '(')
                depth++;
            else if (code[i] == ')' && --depth == 0)
                return i + 1;
        }

        return from;
    }

    [Fact(DisplayName = "IP renewal rows: every server file that reads them is a person's, and asks, or is listed with why it is not")]
    public void EveryReader_IsListed_AndAPersonsAsksFirst()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");

        var problems = ListProblems(code, ForAPerson.Values.SelectMany(f => f), Exceptions.Keys);
        foreach (var (type, files) in ForAPerson)
        {
            var texts = files.Select(f => code.SingleOrDefault(c => Is(PathOf(c.Key), f)).Value).ToList();
            Assert.True(texts.All(t => t is not null), $"A file of {type} was not found (update ForAPerson)");
            Assert.True(texts.Any(t => Asks.IsMatch(t)) && texts.Any(t => Reader.IsMatch(t)), $"{type} no longer reads renewal rows, or no longer asks (update ForAPerson)");
            Assert.True(texts.Any(t => Regex.IsMatch(t, @"\bIpRenewalReadRights\b", RegexOptions.CultureInvariant)), $"{type} does not ask IpRenewalReadRights itself");
            problems.AddRange(OrderProblems(type, texts, AnswersAfter.GetValueOrDefault(type)));
        }

        Assert.True(problems.Count == 0, "The renewal routes follow the caller's rights on the renewal rows:\n  " + string.Join("\n  ", problems));

        // One access check reads only the row's right.
        Assert.Equal(["IpRenewalByHand.cs", "IpRenewalHistorySource.cs"],
            code.Where(c => c.Value.Contains("ReadRightOfAsync", StringComparison.Ordinal)).Select(c => Path.GetFileName(c.Key)).Order(StringComparer.Ordinal));
    }

    [Theory(DisplayName = "IP renewal rows, list controls: each way to read fires in a file that is not listed; a name alone does not")]
    [InlineData("var r = await IpRenewalHistorySource.ReadRowsAsync(e, [id], c, ct);", true)]
    [InlineData("Func<object> f = IpRenewalHistorySource.ReadRowAsync;", true)]
    [InlineData("var r = await IpRenewalHistorySource\n    .ReadRowsAtAsync(e, ids, c, ct);", true)]
    [InlineData("using static Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistorySource;", true)]
    [InlineData("using Rows = Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistorySource;", true)]
    [InlineData("var r = await IpRenewalRowReader.ReadAsync(d, id, 4, app, ct);", true)]
    [InlineData("public sealed class Tool(IpClosedByMistakeReader reader) { }", true)]
    [InlineData("async Task X() { IpRenewalLook look = await w.LookAsync(a, b, ct); }", true)]
    [InlineData("var q = new QueryExpression(IpRenewalPeriodWriter.Table);", true)]
    [InlineData("var q = new QueryExpression(\"sprk_iprenewal\");", true)]
    [InlineData("var q = new QueryExpression { EntityName = \"sprk_iprenewal\" };", true)]
    [InlineData("var r = await e.RetrieveAsync(\"sprk_iprenewal\", id, c, ct);", true)]
    [InlineData("var r = await web.GetAsync($\"sprk_iprenewals({id:D})?$select=sprk_outcome\", ct);", true)]
    [InlineData("var f = \"<fetch><entity name='sprk_iprenewal'></entity></fetch>\";", true)]
    [InlineData("// var r = await IpRenewalHistorySource.ReadRowsAsync(e, [id], c, ct);", false)]
    [InlineData("var right = await IpRenewalHistorySource.ReadRightOfAsync(e, id, ct);", false)]
    [InlineData("string[] tables = [\"sprk_ipright\", \"sprk_iprenewal\"];", false)]
    [InlineData("var q = new QueryExpression(\"sprk_iprenewalstage\");", false)]
    [InlineData("var code = IpClosedByMistakeReader.AnswersDifferCode;", false)]
    [InlineData("var look = await _store.LookAsync(ids, ct);", false)]
    public void ListControls(string source, bool fires)
    {
        var code = new Dictionary<string, string> { ["C:/r/src/server/api/Sprk.Bff.Api/Services/Ip/NewReader.cs"] = SourceScan.CodeText(source.Split('\n')) };

        Assert.Equal(fires ? 1 : 0, ListProblems(code, [], []).Count);
        Assert.Empty(ListProblems(code, ["Services/Ip/NewReader.cs"], []));
        Assert.Equal(fires ? 0 : 1, ListProblems(code, [], ["Services/Ip/NewReader.cs"]).Count);
    }

    [Fact(DisplayName = "IP renewal rows, control of the library Spaarke.Rules.Data: a file of it that reads the rows for a person without the question fires; the listed reader does not")]
    public void TheLibrary_IsScanned()
    {
        const string read = "internal static async Task<int> OfAsync(IGenericEntityService e, Guid person, Guid right, CancellationToken ct) =>\n"
            + "    (await IpRenewalHistorySource.ReadRowsAsync(e, [right], [IpRenewalRowColumns.PeriodColumn], ct)).Count;";
        List<string> Of(string file) => ListProblems(
            new Dictionary<string, string> { [RulesDataLibrary.Folder + file] = SourceScan.CodeText(read.Split('\n')) }, ForAPerson.Values.SelectMany(f => f), []);

        Assert.StartsWith(RulesDataLibrary.Folder + "NewReader.cs reads renewal rows and is not listed", Assert.Single(Of("NewReader.cs")));
        Assert.Empty(ListProblems(
            new Dictionary<string, string> { [RulesDataLibrary.Folder + "IpRenewalHistorySource.cs"] = SourceScan.CodeText(read.Split('\n')) },
            [], ["Spaarke.Rules.Data/IpRenewalHistorySource.cs"]));
        Assert.Contains(SourceScan.ServerSourceFiles().Select(PathOf), f => Is(f, "Spaarke.Rules.Data/IpRenewalHistorySource.cs"));
    }

    [Theory(DisplayName = "IP renewal rows, order controls: no question, a question after the read, and a read through a private member fire; the question first does not")]
    [InlineData("    internal async Task A()\n    {\n        var look = await _decisions.LookAsync(a, b, ct);\n    }", 1)]
    [InlineData("    internal async Task A()\n    {\n        var look = await _decisions.LookAsync(a, b, ct);\n        if (await RenewalsRefusalAsync(c, true, ct) is { } no)\n            return no;\n    }", 1)]
    [InlineData("    internal async Task A() => await B();\n\n    private async Task B() => await C();\n\n    private async Task C() => await _mistakes.ReadAsync(ids, ct);", 1)]
    [InlineData("    public Task<int> A() => D(async () => await _mistakes.ReadInForceAsync(ids, ct));", 1)]
    [InlineData("    internal async Task A()\n    {\n        // await RenewalsRefusalAsync(c, true, ct)\n        await IpRenewalHistorySource.ReadRowsAsync(e, ids, c, ct);\n    }", 1)]
    [InlineData("    internal async Task A()\n    {\n        if (await RenewalsRefusalAsync(c, true, ct) is { } no)\n            return no;\n        await _decisions.LookAsync(a, b, ct);\n    }", 0)]
    [InlineData("    internal async Task A()\n    {\n        await RenewalsRefusalAsync(c, true, ct);\n        await B();\n    }\n\n    private async Task B() => await _mistakes.ReadAsync(ids, ct);", 1)]
    [InlineData("    internal async Task A()\n    {\n        if (await RenewalsRefusalAsync(c, true, ct) is { } no)\n            Log(no);\n        await B();\n    }\n\n    private async Task B() => await _mistakes.ReadAsync(ids, ct);", 1)]
    [InlineData("    internal async Task A()\n    {\n        if (await RenewalsRefusalAsync(c, true, ct).ConfigureAwait(false) is { } no)\n            return (null, no);\n        await B();\n    }\n\n    private async Task B() => await _mistakes.ReadAsync(ids, ct);", 0)]
    [InlineData("    internal async Task A() => await B();\n\n    private async Task B()\n    {\n        await rights.HeldAsync(r, null, ct);\n        await _mistakes.ReadAsync(ids, ct);\n    }", 0)]
    [InlineData("    internal static async Task A(IpClosedByMistakeReader mistakes, int x) => await Nothing(mistakes);", 0)]
    [InlineData("    private async Task B() => await _mistakes.ReadAsync(ids, ct);", 0)]
    public void OrderControls(string type, int problems) => Assert.Equal(problems, OrderProblems("T", [SourceScan.CodeText(type.Split('\n'))]).Count);

    [Theory(DisplayName = "IP renewal rows, order controls of a type that judges as the application: its answer without the question, or before it, fires; after it does not")]
    [InlineData("    internal static async Task A()\n    {\n        await mistakes.ReadAsync(ids, ct);\n        return Results.Ok(AnswerOf(found));\n    }", 1)]
    [InlineData("    internal static async Task A()\n    {\n        var answer = AnswerOf(found);\n        await renewals.HeldAsync(r, null, ct);\n        return Results.Ok(answer);\n    }", 1)]
    [InlineData("    internal static async Task A()\n    {\n        await mistakes.ReadAsync(ids, ct);\n        if (await renewals.HeldAsync(r, null, ct))\n            held.Add(r);\n        return Results.Ok(AnswerOf(found, held));\n    }", 0)]
    public void AnswerControls(string type, int problems) =>
        Assert.Equal(problems, OrderProblems("T", [SourceScan.CodeText(type.Split('\n'))], AnswersAfter["IpUnfinishedList"]).Count);
}
