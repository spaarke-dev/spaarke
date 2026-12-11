using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// <c>validate [content-folder] [--stage load|publish] [--updatable-field path]...</c>: loads the whole content tree and runs the
/// validator over it as one release (task 105 hand-off): the typed loaders for catalogs, parameter sets, signal maps and calendars,
/// the rule validator over every rule file against that reference data, and the cross-file checks
/// (<see cref="ContentReleaseValidator.CheckCatalog"/> and <see cref="ContentReleaseValidator.CheckSignalMaps"/>, once per release).
/// The default stage is <c>publish</c>: a rule whose reference data was not supplied is an error, so the gate cannot pass by
/// forgetting the catalog. The core has no JSON Schema engine (owner question Q-105-1, ADR-029), so the schemas are checked by
/// Ajv in CI (task 202; README "Validating"), not here. Exit 0 clean (warnings allowed), 1 errors, 2 usage.
/// </summary>
internal static class ValidateCommand
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal) { "--stage", "--updatable-field" };
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal);

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        var arguments = CliArguments.Parse(args, ValueOptions, Flags, out var error);
        if (arguments is null)
        {
            stderr.WriteLine(error + " " + Program.Usage);
            return ExitCodes.Usage;
        }

        var stage = arguments.Stage(RuleValidationStage.Publish, out error);
        if (stage is null)
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        var folder = CommandSupport.ResolveContentFolder(arguments, stderr);
        if (folder is null)
        {
            return ExitCodes.Usage;
        }

        var tree = ContentTree.Load(folder);
        var findings = new List<CliFinding>(tree.Findings);
        findings.AddRange(Check(tree, stage.Value, arguments.Values("--updatable-field")));
        findings.Sort(CliFinding.Order);
        CommandSupport.Print(
            stdout,
            findings,
            $"Validated {tree.Rules.Count} rule file(s), {tree.CatalogNames.Count} catalog file(s), {tree.SignalMaps.Count} signal map(s), {tree.Parameters.Count} parameter set(s)");
        return CommandSupport.ExitCodeOf(findings);
    }

    /// <summary>The validator's findings over the rules and the release (the load findings are <see cref="ContentTree.Findings"/>): unsorted.</summary>
    /// <param name="tree">The loaded tree.</param>
    /// <param name="stage">Load or publish.</param>
    /// <param name="updatableFields">The allow-list of fields an UpdateField outcome may write (open item U-05); empty means none supplied.</param>
    public static List<CliFinding> Check(ContentTree tree, RuleValidationStage stage, IReadOnlyList<string> updatableFields)
    {
        var findings = new List<CliFinding>();
        foreach (var rule in tree.Rules)
        {
            var context = new RuleValidationContext
            {
                Stage = stage,
                Catalog = tree.Catalog,
                Parameters = tree.Parameters,
                Calendars = tree.Calendars,
                UpdatableFields = updatableFields.Count == 0 ? null : updatableFields,
                Source = rule.Source,
            };
            findings.AddRange(RuleValidator.Validate(rule.Json, context).Diagnostics.Select(CliFinding.From));
        }

        if (tree.Catalog is not null)
        {
            findings.AddRange(ContentReleaseValidator.CheckCatalog(tree.Catalog, "catalog").Diagnostics.Select(CliFinding.From));
            findings.AddRange(ContentReleaseValidator.CheckSignalMaps(tree.Catalog, tree.SignalMaps).Diagnostics.Select(CliFinding.From));
        }

        return findings;
    }
}
