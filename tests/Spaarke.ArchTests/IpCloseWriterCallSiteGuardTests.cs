using System.Reflection;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4 slice B (uac-r2 condition, 2026-12-09): the ontology writer identity can update an IP right only
/// through ONE call site, the non-routine close of the stage change. Concretely:
/// <list type="number">
/// <item>The writer client's transaction (<see cref="OntologyWriterDataverseClient.ExecuteTransactionAsync"/>, the request list that carries
/// the right's <c>UpdateRequest</c>) is called from exactly one place: <c>DecisionRecordWriter.CommitIpCloseAsync</c>, which refuses any
/// target but a version-conditional <c>sprk_ipright</c> update.</item>
/// <item><c>CommitIpCloseAsync</c> is called from exactly one place: <c>IpStageChange.CloseNonRoutineAsync</c>.</item>
/// <item>No other file that holds the writer client names an IP table (so its <c>UpdateAsync</c> / <c>UpdateIfRowVersionMatchesAsync</c>
/// are not pointed at one).</item>
/// <item>The writer client grows no new method: its public surface is pinned (a general "update any record" method or a second transaction
/// entry point would fail here first).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI).
/// </summary>
/// <remarks>
/// <para><b>Limit.</b> A text scan, not a call graph: a call is recognised by the method name followed by <c>(</c> in comment-stripped
/// source under <c>src/server</c>. "Holds the writer client" means the file names <c>OntologyWriterDataverseClient</c> (every injection site
/// does, ADR-010 concrete registration). A client reached through another object's property would not be seen; none exists today.</para>
/// <para><b>Maintenance.</b> A second legitimate caller needs uac-r2's sign-off: add it to <see cref="AllowedTransactionCallers"/> or
/// <see cref="AllowedCommitCallers"/> with the reason.</para>
/// </remarks>
public class IpCloseWriterCallSiteGuardTests
{
    /// <summary>The one file and method that may send the writer client's transaction.</summary>
    internal static readonly IReadOnlyDictionary<string, string> AllowedTransactionCallers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["DecisionRecordWriter.cs"] = "CommitIpCloseAsync",
    };

    /// <summary>The one file and method that may commit an IP close.</summary>
    internal static readonly IReadOnlyDictionary<string, string> AllowedCommitCallers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["IpStageChange.cs"] = "CloseNonRoutineAsync",
    };

    /// <summary>The writer client's declared public methods (besides constructors). A new one fails <see cref="WriterClientGrowsNoNewMethod"/>.</summary>
    internal static readonly IReadOnlyList<string> PinnedWriterClientMethods =
    [
        "AssignAsync", "CreateAsync", "Dispose", "ExecuteTransactionAsync", "GetWriterUserIdAsync", "RetrieveAsync", "RetrieveByAlternateKeyAsync",
        "RetrieveMultipleAsync", "UpdateAsync", "UpdateIfRowVersionMatchesAsync",
    ];

    private static readonly Regex IpTableName = new("\"sprk_ip[a-z_]*\"|IpRightTable|IpFamilyTable|IpFamilyInvariant\\.RightTable", RegexOptions.CultureInvariant);

    private static Dictionary<string, string> ServerCode() =>
        SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);

    [Fact(DisplayName = "IP close: the writer client's transaction has one caller (CommitIpCloseAsync) and CommitIpCloseAsync has one (IpStageChange)")]
    public void TheWriterTransactionAndTheCommitHaveOneCallSiteEach()
    {
        var code = ServerCode();
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");

        var problems = TransactionCallSites(code).Concat(CommitCallSites(code)).ToList();
        Assert.True(problems.Count == 0,
            "The writer identity's IP right update must stay reachable from the non-routine close only (uac-r2, task 023 criterion 4):\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP close: no other file holding the writer client names an IP table")]
    public void NoOtherWriterClientHolderNamesAnIpTable()
    {
        var problems = IpTableNamers(ServerCode());
        Assert.True(problems.Count == 0,
            "A file that holds OntologyWriterDataverseClient names an IP table; the writer's IP update is the close transaction only:\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP close: the writer client grows no new public method (no general update-any-record entry point)")]
    public void WriterClientGrowsNoNewMethod()
    {
        var declared = typeof(OntologyWriterDataverseClient)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(PinnedWriterClientMethods.OrderBy(n => n, StringComparer.Ordinal), declared);
    }

    [Fact(DisplayName = "IP close call-site guard control (must fire): a second transaction caller, a second commit caller, an IP table in a writer holder")]
    public void GuardFiresOnASecondCaller()
    {
        var code = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [@"C:\src\server\DecisionRecordWriter.cs"] = Body("OntologyWriterDataverseClient _writerClient;",
                "internal async Task CommitIpCloseAsync(IpCloseDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)",
                "{ await _writerClient.ExecuteTransactionAsync([rightUpdate], ct); }"),
            [@"C:\src\server\IpStageChange.cs"] = Body("private static async Task<IResult> CloseNonRoutineAsync(Guid id)",
                "{ await closeWriter.Records.CommitIpCloseAsync(record, update, ct); }"),
            [@"C:\src\server\SneakyIpUpdater.cs"] = Body("OntologyWriterDataverseClient _writer;",
                "Task A() => _writer.ExecuteTransactionAsync([new UpdateRequest { Target = new Entity(\"sprk_ipright\", id) }], ct);",
                "Task B() => _records.CommitIpCloseAsync(record, update, ct);",
                "Task C() => _writer.UpdateAsync(\"sprk_ipright\", id, fields, ct);"),
        };

        var calls = TransactionCallSites(code).Concat(CommitCallSites(code)).ToList();
        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.Contains("SneakyIpUpdater.cs", c, StringComparison.Ordinal));
        Assert.Contains(IpTableNamers(code), p => p.Contains("SneakyIpUpdater.cs", StringComparison.Ordinal));

        // A second call inside the allowed file but outside the allowed method fires too.
        code[@"C:\src\server\DecisionRecordWriter.cs"] += "\n" + Body("internal async Task OtherAsync()", "{ await _writerClient.ExecuteTransactionAsync([x], ct); }");
        Assert.Contains(TransactionCallSites(code), p => p.Contains("DecisionRecordWriter.cs", StringComparison.Ordinal) && p.Contains("OtherAsync", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP close call-site guard control (must not fire): the allowed sites, comments, and an IGenericEntityService transaction")]
    public void GuardIgnoresAllowedSitesCommentsAndOtherClients()
    {
        var code = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [@"C:\src\server\DecisionRecordWriter.cs"] = Body("OntologyWriterDataverseClient _writerClient; const string IpRightTable = \"sprk_ipright\";",
                "internal async Task CommitIpCloseAsync(IpCloseDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)",
                "{ await _writerClient.ExecuteTransactionAsync([rightUpdate], ct); }"),
            [@"C:\src\server\IpStageChange.cs"] = Body("private static async Task<IResult> CloseNonRoutineAsync(Guid id)",
                "{ await closeWriter.Records.CommitIpCloseAsync(record, update, ct); }"),
            // An app-only transaction in a file that does not hold the writer client is not the writer's.
            [@"C:\src\server\InvoiceService.cs"] = Body("IGenericEntityService _entities;", "Task A() => _entities.ExecuteTransactionAsync(requests, ct);"),
            // A mention in a comment (CodeText strips it) is not a call.
            [@"C:\src\server\Notes.cs"] = SourceScan.CodeText(["OntologyWriterDataverseClient _w; // _w.ExecuteTransactionAsync(x) and CommitIpCloseAsync( sprk_ipright"]),
        };

        Assert.Empty(TransactionCallSites(code));
        Assert.Empty(CommitCallSites(code));
        Assert.Empty(IpTableNamers(code));
    }

    private static string Body(params string[] lines) => SourceScan.CodeText(lines);

    /// <summary>Writer-client transaction calls outside the allowed method: in files that hold the client.</summary>
    internal static List<string> TransactionCallSites(IReadOnlyDictionary<string, string> code) =>
        CallsOutside(code.Where(kv => kv.Value.Contains("OntologyWriterDataverseClient", StringComparison.Ordinal)),
            "ExecuteTransactionAsync(", AllowedTransactionCallers);

    /// <summary><c>CommitIpCloseAsync</c> calls outside the allowed method (the declaration itself is not a call).</summary>
    internal static List<string> CommitCallSites(IReadOnlyDictionary<string, string> code) =>
        CallsOutside(code, "CommitIpCloseAsync(", AllowedCommitCallers);

    /// <summary>Files holding the writer client, other than the Decision Record writer, that name an IP table.</summary>
    internal static List<string> IpTableNamers(IReadOnlyDictionary<string, string> code) =>
        code.Where(kv => kv.Value.Contains("OntologyWriterDataverseClient", StringComparison.Ordinal)
                         && !Path.GetFileName(kv.Key).Equals("DecisionRecordWriter.cs", StringComparison.Ordinal)
                         && IpTableName.IsMatch(kv.Value))
            .Select(kv => $"{Path.GetFileName(kv.Key)} names an IP table ({IpTableName.Match(kv.Value).Value})")
            .ToList();

    private static List<string> CallsOutside(
        IEnumerable<KeyValuePair<string, string>> files, string call, IReadOnlyDictionary<string, string> allowed)
    {
        var problems = new List<string>();
        foreach (var (path, text) in files)
        {
            var file = Path.GetFileName(path);
            var name = call.TrimEnd('(');
            for (var at = text.IndexOf(call, StringComparison.Ordinal); at >= 0; at = text.IndexOf(call, at + call.Length, StringComparison.Ordinal))
            {
                if (IsDeclaration(text, at, name))
                    continue;
                var method = EnclosingMethod(text, at);
                if (allowed.TryGetValue(file, out var allowedMethod) && method == allowedMethod)
                    continue;
                problems.Add($"{file}:{SourceScan.LineOf(text, at)} calls {name} from {method ?? "?"}");
            }
        }

        return problems;
    }

    /// <summary>True when the occurrence is the method's own declaration (preceded by its return type, e.g. <c>Task CommitIpCloseAsync(</c>).</summary>
    private static bool IsDeclaration(string text, int at, string name)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        var before = text[lineStart..at];
        return Regex.IsMatch(before, @"\b(Task|void|public|internal|private|static|async)\b[^.=(]*$") && !before.TrimEnd().EndsWith('.');
    }

    private static readonly Regex MethodDeclaration = new(
        @"(?:private|internal|public|protected)[^\n;={}]*?\b(?:Task(?:<[^\n]*?>)?|void|IResult|[A-Za-z<>\[\]?]+)\s+([A-Z][A-Za-z0-9_]*)\s*\(",
        RegexOptions.CultureInvariant);

    /// <summary>The name of the last method declared before <paramref name="at"/>.</summary>
    private static string? EnclosingMethod(string text, int at) =>
        MethodDeclaration.Matches(text[..at]).LastOrDefault()?.Groups[1].Value;
}
