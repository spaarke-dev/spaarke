using Spaarke.Rules.Cli.Golden;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// <c>golden [content-folder]</c>: runs the golden suites over the content folder, the date suite (<c>golden/date-edge-cases</c>,
/// <see cref="DateGoldenSuite"/>) and the fact suite (<c>golden/facts</c>, <see cref="FactGoldenSuite"/>). Exit 0 when every
/// active scenario passes, 1 when any fails. Skipped scenarios (reserved, unconfirmed, phase 3) are listed with their counts and
/// never count as passing. Per-rule golden cases (<c>golden/{JUR}/{AREA}/</c>) are defined by the content tasks; this command
/// does not run them, and says so when such files exist, so nobody reads their silence as a pass.
/// </summary>
internal static class GoldenCommand
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal);

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        var arguments = CliArguments.Parse(args, ValueOptions, Flags, out var error);
        if (arguments is null)
        {
            stderr.WriteLine(error + " " + Program.Usage);
            return ExitCodes.Usage;
        }

        var folder = CommandSupport.ResolveContentFolder(arguments, stderr);
        if (folder is null)
        {
            return ExitCodes.Usage;
        }

        var tree = ContentTree.Load(folder);
        var results = new List<GoldenSuiteResult> { DateGoldenSuite.Run(tree.Root), FactGoldenSuite.Run(tree) };
        foreach (var result in results)
        {
            foreach (var line in result.Summary)
            {
                stdout.WriteLine(line);
            }
        }

        var notRun = PerRuleCaseFiles(tree.Root);
        if (notRun > 0)
        {
            stdout.WriteLine($"Per-rule golden cases: {notRun} file(s) under golden/{{JUR}}/{{AREA}}/ are not run by this command (their format belongs to the content tasks).");
        }

        // A tree whose load found errors cannot be trusted to have evaluated the rules it names: say so, but the load errors are
        // the validate command's business, so only the golden failures decide this exit code.
        var failures = results.SelectMany(r => r.Failures).ToList();
        failures.Sort(CliFinding.Order);
        CommandSupport.Print(stdout, failures, "Golden");
        return CommandSupport.ExitCodeOf(failures);
    }

    private static int PerRuleCaseFiles(string root)
    {
        var golden = Path.Combine(root, "golden");
        if (!Directory.Exists(golden))
        {
            return 0;
        }

        var known = new[] { "date-edge-cases", "facts" };
        return Directory.EnumerateDirectories(golden)
            .Where(directory => !known.Contains(Path.GetFileName(directory), StringComparer.Ordinal))
            .Sum(directory => Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Count());
    }
}
