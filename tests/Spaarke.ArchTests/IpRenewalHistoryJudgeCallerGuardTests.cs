using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1b: every caller of the one judgement of a right's renewal history (<c>IpRenewalHistory.Judge</c>) and the
/// lapsed period it passes. After a reinstatement that period decides which open rows no longer count as open, so a caller that passes null sees another
/// open period than the fact document and W3. The parameter is required, so a new caller has to state it; this guard has to list the new caller.
/// The call has to name the type, so a <c>using static</c> of it and an alias for it, <c>global</c> ones too, are refused in every file, listed or not.
/// Enforced by: this source scan of <c>src/server</c>, with must-fire controls (a caller that is not listed, a listed caller that passes null, a method
/// group, a second call, a <c>using static</c>, an alias) and must-not-fire controls (the listed calls, a call in a comment, another type's <c>Judge</c>,
/// an ordinary namespace using, a using of another type). Not covered: reflection, and a using that a project file declares.
/// </summary>
public class IpRenewalHistoryJudgeCallerGuardTests
{
    /// <summary>Each file that calls the judge, once, and its last argument.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Callers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // The facts of every reader (IpFactSource, the rules job): a right without a reinstatement answer is withheld there, not judged.
        ["Spaarke.Rules.Data/IpFactAssembly.cs"] = "reinstatement.SkippedThroughPeriod",
        ["Services/Ip/Renewals/IpRenewalPeriodWriter.cs"] = "reinstatement.SkippedThroughPeriod",

        // Only whether the period has a later one, for the true outcome Abandoned.
        ["Services/Ip/Renewals/IpRenewalDecisionWriter.cs"] = "reinstatement.SkippedThroughPeriod",

        // The engine compares the facts it holds with the rows, so the limit is the facts' own.
        ["Services/Rules/Evaluation/RenewalInputsReader.cs"] =
            "facts.TryGet(\"asset.renewal.reinstatement.skippedThroughPeriod\", out var skipped) ? (int?)skipped.Integer : null",

        // The one null: the reinstatement route has to see every row of the lapse it answers, a second lapse included.
        ["Services/Ip/IpStageChange.Reinstatement.cs"] = "skippedThroughPeriod: null",
    };

    private static readonly Regex NamesJudge = new(@"\bIpRenewalHistory\s*\.\s*Judge\b", RegexOptions.CultureInvariant);

    /// <summary><c>using static ...IpRenewalHistory;</c> and <c>using X = ...IpRenewalHistory;</c>, with or without <c>global</c>.</summary>
    private static readonly Regex HidesTheType =
        new(@"\busing\s+(?:static\s+|@?\w+\s*=\s*)(?:[@\w]+\s*(?:\.|::)\s*)*@?IpRenewalHistory\s*;", RegexOptions.CultureInvariant);

    /// <summary>The problems in <paramref name="code"/> (path to comment-free code).</summary>
    internal static List<string> Problems(IReadOnlyDictionary<string, string> code)
    {
        var problems = new List<string>();
        foreach (var (path, text) in code.Select(c => (c.Key.Replace('\\', '/'), c.Value)))
        {
            if (HidesTheType.IsMatch(text))
                problems.Add($"{path} names IpRenewalHistory in a using static or an alias; write the type at the call");
            var arguments = NamesJudge.Matches(text).Select(m => LastArgument(text, m.Index + m.Length)).ToList();
            if (arguments.Count == 0)
                continue;
            if (Callers.FirstOrDefault(c => path.EndsWith("/" + c.Key, StringComparison.Ordinal)) is not { Key: not null } listed)
                problems.Add($"{path} judges a renewal history and is not listed");
            else if (arguments is not [var only] || only != listed.Value)
                problems.Add($"{path} passes [{string.Join(" | ", arguments.Select(a => a ?? "no call"))}], not [{listed.Value}]");
        }

        return problems;
    }

    /// <summary>The last argument of the call whose opening parenthesis (type arguments aside) follows <paramref name="at"/>, its spaces made one; null for no call.</summary>
    private static string? LastArgument(string text, int at)
    {
        var open = Regex.Match(text[at..], @"\A(?:<[^()]*?>)?\s*\(", RegexOptions.CultureInvariant);
        if (!open.Success)
            return null;
        var (depth, start) = (1, at + open.Length);
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(' or '[' or '{': depth++; break;
                case ')' or ']' or '}' when --depth == 0:
                    return Regex.Replace(text[start..i], @"\s+", " ", RegexOptions.CultureInvariant).Trim();
                case ',' when depth == 1: start = i + 1; break;
            }
        }

        return null;
    }

    [Fact(DisplayName = "IP renewal history: every caller of the judge is listed with the skip limit it passes, and only the reinstatement route passes null")]
    public void EveryCaller_PassesTheLapsedPeriodItIsListedWith()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(f => f, f => SourceScan.CodeText(File.ReadAllLines(f)), StringComparer.Ordinal);
        Assert.True(code.Count > 500, $"Only {code.Count} server files scanned; the scan is looking at the wrong folder.");

        var problems = Problems(code);

        Assert.True(problems.Count == 0, "Pass the skip limit of the right's reinstatements (IpReinstatementReader) and list the caller:\n  "
                                         + string.Join("\n  ", problems));
        foreach (var caller in Callers.Keys)
        {
            Assert.True(code.Any(c => c.Key.Replace('\\', '/').EndsWith("/" + caller, StringComparison.Ordinal) && NamesJudge.IsMatch(c.Value)),
                $"{caller} no longer judges a renewal history (update Callers)");
        }

        Assert.Equal(["Services/Ip/IpStageChange.Reinstatement.cs"], Callers.Where(c => c.Value == "skippedThroughPeriod: null").Select(c => c.Key));
    }

    [Fact(DisplayName = "IP renewal history judge-caller guard controls")]
    public void Controls()
    {
        static List<string> Of(string file, string source) =>
            Problems(new Dictionary<string, string> { ["C:/r/src/server/api/Sprk.Bff.Api/Services/" + file] = SourceScan.CodeText(source.Split('\n')) });
        const string writer = "Ip/Renewals/IpRenewalPeriodWriter.cs";
        const string good = "var h = IpRenewalHistory.Judge(rows, period.RightId, me, creators, reinstatement.SkippedThroughPeriod);";

        Assert.Single(Of("Ip/NewReader.cs", good));
        Assert.Single(Of("Ip/NewReader.cs", "Func<int> f = IpRenewalHistory.Judge;"));
        Assert.Single(Of(writer, "var h = IpRenewalHistory.Judge(rows, period.RightId, me, creators, null);"));
        Assert.Single(Of(writer, "var h = IpRenewalHistory.Judge<IpRenewalRow>(rows, period.RightId, me, creators, skippedThroughPeriod: null);"));
        Assert.Single(Of(writer, "var h = IpRenewalHistory.Judge(rows, F(1, reinstatement.SkippedThroughPeriod));"));
        Assert.Single(Of(writer, good + "\n" + good));

        foreach (var hidden in new[]
                 {
                     "using static Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistory;", "global using static Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistory;",
                     "using static global::Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistory ;", "using  static\n    Renewals . IpRenewalHistory;",
                     "using History = Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistory;", "global using H = global::Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistory;",
                     "using @H=IpRenewalHistory;",
                     "using static Spaarke.Rules.Data.IpRenewalHistory;", "global using static global::Spaarke.Rules.Data.IpRenewalHistory;",
                     "using History = Spaarke.Rules.Data.IpRenewalHistory;",
                 })
        {
            Assert.Single(Of("Ip/NewReader.cs", hidden + "\nvar h = Judge(rows, id, me, creators, null);"));
            Assert.Single(Of(writer, hidden + "\n" + good));
        }

        Assert.Empty(Of("Ip/NewReader.cs", "using Sprk.Bff.Api.Services.Ip.Renewals;\nglobal using Sprk.Bff.Api.Services.Ip;"));
        Assert.Empty(Of("Ip/NewReader.cs", "using static Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistorySource;\nusing Source = Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistorySource;"));
        Assert.Empty(Of("Ip/NewReader.cs", "global using Spaarke.Rules.Data;"));
        Assert.Empty(Of("Ip/NewReader.cs", "using static Spaarke.Rules.Data.IpRenewalHistorySource;"));
        // A caller inside the library is a caller like any other.
        Assert.Single(Problems(new Dictionary<string, string> { ["C:/r/" + RulesDataLibrary.Folder + "NewReader.cs"] = good }));
        Assert.Empty(Of("Ip/NewReader.cs", "// using static Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalHistory;"));
        Assert.Empty(Of(writer, good));
        Assert.Empty(Of(writer, "var h = IpRenewalHistory.Judge(\n    rows, period.RightId, me, creators,\n    reinstatement.SkippedThroughPeriod);"));
        Assert.Empty(Of("Ip/NewReader.cs", "// " + good));
        Assert.Empty(Of("Ip/NewReader.cs", "var t = Judge(row, recordId, rightId);"));
        Assert.Empty(Of("Ip/IpStageChange.Reinstatement.cs", "var h = IpRenewalHistory.Judge(rows, id, me, creators, skippedThroughPeriod: null);"));
    }
}
