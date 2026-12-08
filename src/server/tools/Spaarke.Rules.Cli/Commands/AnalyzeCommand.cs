using System.Text.Json;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// <c>analyze [content-folder] [--stage load|publish] [--ip-filing-types file] [--with-validator] [--updatable-field path]...</c>:
/// static analysis over the release (tasks 110 and 111). It calls both <see cref="StructuralChecks.Run"/> (SA1xx) and
/// <see cref="DeepChecks.Run"/> (SA2xx; there is no combined runner) and prints their findings together in check-id order, each
/// with its check id. Gap findings (SA211, SA212, SA219) and incomplete overlap analysis (SA209) are warnings, as the core registers them, so they do not fail the run.
/// The signal maps are passed in (otherwise SA113 flags an Action that only a signal map uses) with the catalog file names.
/// </summary>
/// <remarks>
/// <para><c>--with-validator</c> also runs the validator (see <see cref="ValidateCommand"/>) and folds each validator/analysis pair
/// (<see cref="AnalysisCheckInfo.ValidatorCode"/>: SA111 and RV050, SA112 and RV051, SA115 and RV110) into one line: the
/// analysis finding is printed, with a note naming the validator code, and the validator's duplicate is dropped.</para>
/// <para><c>--ip-filing-types</c> reads the IP filing-type reference export (<c>sprk_ipfilingtype_ref.json</c>, rows with
/// <c>sprk_code</c>) as <see cref="IpReferenceCodes"/> for filing types (SA143), as the IP module publishes them (IP task 016).
/// The other kinds have no list yet (OQ-110-4): at the load stage they are unchecked, at the publish stage SA149 reports them.
/// The default stage is <c>load</c> for that reason.</para>
/// </remarks>
internal static class AnalyzeCommand
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal) { "--stage", "--ip-filing-types", "--updatable-field" };
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "--with-validator" };

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr)
    {
        var arguments = CliArguments.Parse(args, ValueOptions, Flags, out var error);
        if (arguments is null)
        {
            stderr.WriteLine(error + " " + Program.Usage);
            return ExitCodes.Usage;
        }

        var stage = arguments.Stage(RuleValidationStage.Load, out error);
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

        IpReferenceCodes? ipCodes = null;
        if (arguments.Value("--ip-filing-types") is { } ipFile)
        {
            try
            {
                ipCodes = ReadFilingTypes(ipFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                stderr.WriteLine("--ip-filing-types '" + ipFile + "' does not read: " + ex.Message);
                return ExitCodes.Usage;
            }
        }

        var tree = ContentTree.Load(folder);
        var withValidator = arguments.Has("--with-validator");

        // Load findings come first, in file order; the validator's, if asked for, and the analysis follow in check-id order.
        var loadFindings = new List<CliFinding>(tree.Findings);
        var validatorFindings = new List<CliFinding>();
        if (withValidator)
        {
            validatorFindings = ValidateCommand.Check(tree, stage.Value, arguments.Values("--updatable-field")).ToList();
        }
        else
        {
            // Without the validator nothing else reports a rule file that does not parse.
            loadFindings.AddRange(tree.Rules.Where(r => r.ParseError is not null).Select(r =>
                new CliFinding(ContentSeverity.Error, "LOAD-RULE", r.Source, r.ParseError!.Pointer, r.ParseError.Detail)));
        }

        var input = new AnalysisInput
        {
            Rules = tree.Rules.Where(r => r.Document is not null).Select(r => new AnalysisRuleFile(r.Source, r.Document!)).ToList(),
            Catalog = tree.Catalog,
            CatalogNames = tree.CatalogNames,
            SignalMaps = tree.SignalMaps.Select(m => new AnalysisSignalMapFile(m.Key, m.Value)).ToList(),
            IpReferenceCodes = ipCodes,
            Stage = stage.Value,
        };
        var analysis = StructuralChecks.Run(input).Findings.Concat(DeepChecks.Run(input).Findings).Select(CliFinding.From).ToList();

        var folded = Fold(validatorFindings, analysis);
        loadFindings.Sort(CliFinding.Order);
        var release = folded.Validator.Concat(folded.Analysis).ToList();
        release.Sort(CliFinding.ByCode);

        var all = loadFindings.Concat(release).ToList();
        CommandSupport.Print(
            stdout,
            all,
            $"Analyzed {input.Rules.Count} rule(s), {tree.CatalogNames.Count} catalog file(s), {tree.SignalMaps.Count} signal map(s) with {AnalysisChecks.All.Count} checks");
        return CommandSupport.ExitCodeOf(all);
    }

    /// <summary>
    /// Folds validator/analysis pairs (<see cref="AnalysisCheckInfo.ValidatorCode"/>): where an analysis finding repeats a validator
    /// finding at the same file, rule and pointer, the validator finding is dropped and the analysis finding says it also stands
    /// for the validator code. Findings with no partner are kept as they are.
    /// </summary>
    internal static (List<CliFinding> Validator, List<CliFinding> Analysis) Fold(IReadOnlyList<CliFinding> validator, IReadOnlyList<CliFinding> analysis)
    {
        var dropped = new HashSet<CliFinding>(ReferenceEqualityComparer.Instance);
        var merged = new List<CliFinding>(analysis.Count);
        foreach (var finding in analysis)
        {
            var code = AnalysisChecks.Find(finding.Code)?.ValidatorCode;
            var partner = code is null
                ? null
                : validator.FirstOrDefault(v => !dropped.Contains(v)
                    && string.Equals(v.Code, code, StringComparison.Ordinal)
                    && string.Equals(v.Source, finding.Source, StringComparison.Ordinal)
                    && string.Equals(v.RuleKey, finding.RuleKey, StringComparison.Ordinal)
                    && string.Equals(v.Pointer, finding.Pointer, StringComparison.Ordinal));
            if (partner is null)
            {
                merged.Add(finding);
                continue;
            }

            dropped.Add(partner);
            merged.Add(finding with { Message = finding.Message + " (also " + code + ")" });
        }

        return (validator.Where(v => !dropped.Contains(v)).ToList(), merged);
    }

    /// <summary>The filing-type codes of the IP reference export (<c>rows[].sprk_code</c>) as the filing-type list.</summary>
    private static IpReferenceCodes ReadFilingTypes(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("the file has no 'rows' array");
        }

        var codes = new List<string>();
        var version = string.Empty;
        foreach (var row in rows.EnumerateArray())
        {
            if (!row.TryGetProperty("sprk_code", out var code) || code.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("a row has no 'sprk_code'");
            }

            codes.Add(code.GetString()!);
            if (version.Length == 0 && row.TryGetProperty("sprk_contentversion", out var v) && v.ValueKind == JsonValueKind.String)
            {
                version = v.GetString()!;
            }
        }

        return new IpReferenceCodes(
            "sprk_ipfilingtype_ref-" + version,
            new Dictionary<IpReferenceKind, IReadOnlyCollection<string>> { [IpReferenceKind.FilingType] = codes });
    }
}
