using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #4367 (ontology-platform-r1; ADR-015): <c>SignalClosureService</c> logs a fault's type name, never the exception object. A Dataverse
/// exception's message and stack can carry record data (ids, names), and these lines run in the nightly Signal job and on the per-request
/// finance alert read (<c>ReadPolicyPagesAsync</c>). Every catch in the file logs <c>ex.GetType().Name</c> as <c>{ExceptionType}</c> instead.
/// </summary>
/// <remarks>
/// Enforced by: this source scan (CI and the Stop hook). It finds each logger call in the file and fails when the variable of any
/// <c>catch (… name)</c> in the file is passed to it as an argument of its own (<c>name,</c> or <c>name)</c>); <c>name.GetType().Name</c> is
/// allowed. Scope is this one file (zero violations; other Signals files are not covered by #4367). Controls:
/// <see cref="TheDetector_FiresOnAnExceptionArgument"/> and <see cref="TheDetector_StaysQuietOnTheTypeName"/>.
/// </remarks>
public class SignalClosureServiceExceptionLogGuardTests
{
    private static readonly Regex CatchVariable = new(@"catch\s*\(\s*[\w.]+\s+(\w+)\s*\)", RegexOptions.Compiled);
    private static readonly Regex LoggerCall = new(@"\.Log(?:Trace|Debug|Information|Warning|Error|Critical)\s*\((?<args>[^;]*)\)\s*;", RegexOptions.Compiled | RegexOptions.Singleline);

    internal static IReadOnlyList<string> Violations(string code)
    {
        var names = CatchVariable.Matches(code).Select(m => m.Groups[1].Value).Distinct().ToList();
        var found = new List<string>();
        foreach (Match call in LoggerCall.Matches(code))
        {
            var args = call.Groups["args"].Value;
            foreach (var name in names)
            {
                if (Regex.IsMatch(args, $@"(?<![\w.]){Regex.Escape(name)}\s*[,)]"))
                {
                    var line = code[..call.Index].Count(c => c == '\n') + 1;
                    found.Add($"line {line}: passes the exception '{name}' to the logger; log {name}.GetType().Name as {{ExceptionType}} instead");
                }
            }
        }

        return found;
    }

    [Fact(DisplayName = "#4367 ADR-015: SignalClosureService logs a fault's type name, never the exception object")]
    public void SignalClosureService_LogsNoExceptionObject()
    {
        var path = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "Signals", "SignalClosureService.cs");
        var code = string.Join('\n', SourceScan.ReadLines(path));
        var violations = Violations(code);
        Assert.True(violations.Count == 0, "SignalClosureService.cs: " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "#4367 control: the detector fires on an exception passed to the logger")]
    public void TheDetector_FiresOnAnExceptionArgument()
    {
        const string code = """
            try { Read(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed, ex,
                    "Policy {PolicyCode} could not be read ({ExceptionType}).", code, ex.GetType().Name);
            }
            try { Write(); }
            catch (TimeoutException fault) { _logger.LogWarning(fault, "Timed out."); }
            """;
        Assert.Equal(2, Violations(code).Count);
    }

    [Fact(DisplayName = "#4367 control: the detector stays quiet on the type name")]
    public void TheDetector_StaysQuietOnTheTypeName()
    {
        const string code = """
            try { Read(); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(OntologyWriterEvents.EvaluatorPolicyFailed,
                    "Policy {PolicyCode} could not be read ({ExceptionType}).", code, ex.GetType().Name);
                _logger.LogWarning("Signals read: {Count} ({Kind}).", rows.Count, ex.GetType().Name);
            }
            """;
        Assert.Empty(Violations(code));
    }
}
