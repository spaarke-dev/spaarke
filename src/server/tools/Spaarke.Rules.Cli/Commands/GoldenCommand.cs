using Spaarke.Rules.Cli.Golden;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// <c>golden [content-folder]</c>: runs the golden suites over the content folder, the date suite (<c>golden/date-edge-cases</c>,
/// <see cref="DateGoldenSuite"/>), the fact suite (<c>golden/facts</c>, <see cref="FactGoldenSuite"/>) and the per-rule suite
/// (<c>golden/{JUR}/{AREA}/{ruleKey}.json</c>, <see cref="RuleGoldenSuite"/>, format defined by task 205). Exit 0 when every
/// active scenario and rule case passes, 1 when any fails. Skipped scenarios (reserved, unconfirmed, phase 3) are listed with their
/// counts and never count as passing; a rule of the release with no golden case is a failure.
/// The load findings of the content tree (layout, loaders, and rule files that do not parse, <c>LOAD-RULE</c>) are printed and fail
/// the run: a rule left out of the load is a rule the suites did not evaluate (review wave 4a, R4a-5). A run that evaluated no rule
/// fails too, unless <c>--allow-no-rules</c> is given.
/// </summary>
internal static class GoldenCommand
{
    /// <summary>The flag that lets a release with no evaluable rule pass the fact suite.</summary>
    public const string AllowNoRules = "--allow-no-rules";

    /// <summary>The finding when no suite evaluated a rule.</summary>
    public const string NoRulesCode = "GOLDEN-NO-RULES";

    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { AllowNoRules };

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
        var results = new List<GoldenSuiteResult> { DateGoldenSuite.Run(tree.Root), FactGoldenSuite.Run(tree), RuleGoldenSuite.Run(tree) };
        foreach (var result in results)
        {
            foreach (var line in result.Summary)
            {
                stdout.WriteLine(line);
            }
        }

        // R4a-5: a run in which neither the fact suite nor the per-rule suite evaluated a rule proves nothing about the rules.
        var evaluated = results.SelectMany(r => r.RulesEvaluated).Distinct(StringComparer.Ordinal).Count();
        stdout.WriteLine($"Rules evaluated: {evaluated}.");
        var noRules = new List<CliFinding>();
        if (evaluated == 0 && !arguments.Has(AllowNoRules))
        {
            noRules.Add(new CliFinding(
                ContentSeverity.Error,
                NoRulesCode,
                "rules",
                string.Empty,
                "no rule was evaluated by the fact or the per-rule suite, so the run proves nothing about the rules; pass "
                + AllowNoRules + " when a release without rules is intended."));
        }

        // A tree whose load found errors cannot be trusted to have evaluated the rules it names (R4a-5): the load findings, including
        // each rule file that does not parse and so was left out of every suite, are printed with the golden failures and decide the
        // exit code with them.
        var failures = results.SelectMany(r => r.Failures).ToList();
        failures.AddRange(noRules);
        failures.AddRange(tree.Findings);
        failures.AddRange(tree.Rules.Where(r => r.ParseError is not null).Select(r =>
            new CliFinding(ContentSeverity.Error, "LOAD-RULE", r.Source, r.ParseError!.Pointer, r.ParseError.Detail)));
        failures.Sort(CliFinding.Order);
        CommandSupport.Print(stdout, failures, "Golden");
        return CommandSupport.ExitCodeOf(failures);
    }
}
