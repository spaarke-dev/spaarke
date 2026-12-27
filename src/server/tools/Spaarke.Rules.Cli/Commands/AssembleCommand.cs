using Spaarke.Rules.Cli.Drafts;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// <c>assemble [content-folder] --drafts folder --out folder [--report folder] [--label label] [--updatable-field path]... [--accept-doubt key]...</c>
/// (task 213): assembles one release tree from the curated content and the task 203 drafts (<see cref="DraftAssembler"/>) into
/// <c>--out</c>, which must be missing or empty, and writes <c>coverage.json</c> and <c>coverage.md</c> into <c>--report</c>
/// (default: <c>--out</c>). The tree is then built with
/// <c>build-bundle {out} --allow-uncited-drafts --out releases/{label} ...</c>. Neither input folder is changed. An included draft with an
/// open question for a patent attorney stops the run and leaves no tree, unless <c>--accept-doubt</c> names it, and so do
/// included migrated or Helios drafts without the list of these questions; the tree gets a copy of the list (<see cref="OpenDoubts"/>). Exit 0 assembled
/// (warnings allowed), 1 an error on curated content or a draft signal map (nothing is reported), 2 usage.
/// </summary>
internal static class AssembleCommand
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal) { "--drafts", "--out", "--report", "--label", "--updatable-field", OpenDoubts.Option };
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal);

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        var arguments = CliArguments.Parse(args, ValueOptions, Flags, out var error);
        if (arguments is null)
        {
            stderr.WriteLine(error + " " + Program.Usage);
            return ExitCodes.Usage;
        }

        var drafts = arguments.Value("--drafts");
        var outFolder = arguments.Value("--out");
        if (drafts is null || outFolder is null)
        {
            stderr.WriteLine("assemble needs --drafts and --out. " + Program.Usage);
            return ExitCodes.Usage;
        }

        var folder = CommandSupport.ResolveContentFolder(arguments, stderr);
        if (folder is null)
        {
            return ExitCodes.Usage;
        }

        if (!Directory.Exists(drafts))
        {
            stderr.WriteLine("The drafts folder '" + drafts + "' does not exist.");
            return ExitCodes.Usage;
        }

        outFolder = Path.GetFullPath(outFolder);
        if (Directory.Exists(outFolder) && Directory.EnumerateFileSystemEntries(outFolder).Any())
        {
            stderr.WriteLine("The output folder '" + outFolder + "' is not empty; assemble writes a whole tree and replaces nothing.");
            return ExitCodes.Usage;
        }

        var full = Path.GetFullPath(folder);
        if (outFolder.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || string.Equals(outFolder, full, StringComparison.OrdinalIgnoreCase))
        {
            stderr.WriteLine("The output folder must be outside the content folder, so the assembled tree is never read as curated content.");
            return ExitCodes.Usage;
        }

        var failures = new List<CliFinding>();
        var result = DraftAssembler.Assemble(folder, drafts, outFolder, arguments.Values("--updatable-field"), failures);
        if (result is null)
        {
            failures.Sort(CliFinding.Order);
            CommandSupport.Print(stdout, failures, "Assembly stopped");
            stdout.WriteLine("No coverage report was written.");
            return ExitCodes.Errors;
        }

        var releaseDrafts = result.Drafts.Where(d => d.Included).Select(d => d.RuleKey).ToHashSet(StringComparer.Ordinal);
        var migrated = ContentTree.Load(outFolder).Rules.Any(r => r.Document is { } rule && releaseDrafts.Contains(rule.RuleKey) && OpenDoubts.IsMigrated(rule));
        var accepted = OpenDoubts.Accept(folder, releaseDrafts, migrated, arguments.Values(OpenDoubts.Option), stdout);
        if (accepted is null)
        {
            Directory.Delete(outFolder, recursive: true); // Empty or missing before this run: a refused tree must not be built from.
            stdout.WriteLine("No release tree and no coverage report was written.");
            return ExitCodes.Errors;
        }

        OpenDoubts.CopyTo(outFolder, folder, accepted);
        result = result with { OpenDoubts = accepted };
        var label = arguments.Value("--label") ?? "assembled";
        CoverageReport.Write(result, arguments.Value("--report") ?? outFolder, label);
        var included = result.Drafts.Count(d => d.Included);
        stdout.WriteLine(
            "Assembled " + (result.CuratedRules + included) + " rule(s): " + result.CuratedRules + " curated, " + included + " of "
            + result.Drafts.Count + " draft(s) included, " + (result.Drafts.Count - included) + " excluded (" + result.Passes + " pass(es)).");
        foreach (var group in result.Drafts.Where(d => !d.Included).GroupBy(d => d.Reason!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            stdout.WriteLine("  excluded " + group.Key + ": " + group.Count());
        }

        stdout.WriteLine("Wrote " + outFolder + " and the coverage report.");
        return ExitCodes.Ok;
    }
}
