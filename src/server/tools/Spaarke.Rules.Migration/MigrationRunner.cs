using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Reports;
using Spaarke.Rules.Migration.Vocabulary;

namespace Spaarke.Rules.Migration;

/// <summary>Process exit codes of the tool.</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int Usage = 1;

    /// <summary>The legacy folder or an allow-listed table is missing or unreadable.</summary>
    public const int MissingInput = 2;

    /// <summary>Something asked for a forbidden legacy file (credentials or personal data). Nothing was opened.</summary>
    public const int ForbiddenRefused = 3;

    /// <summary>A hard self-check failed (rule count, row counts against the manifest, or the privacy check).</summary>
    public const int SelfCheckFailed = 4;

    /// <summary>A table that is not on the allow-list was asked for.</summary>
    public const int NotAllowListed = 5;

    /// <summary>The spike plan and the legacy data disagree (a missing rule, a broken chain or a legacy contradiction): no draft is written.</summary>
    public const int AssemblyStopped = 6;
}

/// <summary>What to run. <see cref="ExpectedRules"/> is the hard rule-count check (3,415 for the frozen legacy database). <see cref="Assemble"/> runs spike plan steps 4 to 7 (task 004).</summary>
public sealed record MigrationRequest(string LegacyFolder, int ExpectedRules, bool Freeze, bool Classify, bool Vocabulary, bool Assemble = false);

/// <summary>The outcome of a run: the exit code, the report texts to write (file name to content), a summary for the console and the spike drafts (path under the drafts folder to content; empty unless assembled).</summary>
public sealed record MigrationResult(int ExitCode, IReadOnlyDictionary<string, string> Reports, IReadOnlyList<string> Messages)
{
    public IReadOnlyDictionary<string, string> Drafts { get; init; } = new SortedDictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// Spike plan steps 0 to 3 as one pipeline: freeze (hash and count every allow-listed file), normalise,
/// classify, extract the vocabulary, then self-check against the review's numbers. On request it also runs
/// steps 4 to 7 (<see cref="SpikeAssembly"/>): the drafts pass the same privacy check. Loading, computing and
/// rendering are pure; writing the files is the caller's job, so the whole run is testable without a disk
/// except for the legacy folder.
/// </summary>
public static class MigrationRunner
{
    public const string FreezeFile = "freeze-manifest.json";
    public const string ClassificationFile = "classification.json";
    public const string VocabularyFile = "vocabulary.json";
    public const string CountsFile = "counts.md";

    public static MigrationResult Run(MigrationRequest request)
    {
        ForbiddenTables.EnsureAllowed(request.LegacyFolder);
        if (!Directory.Exists(request.LegacyFolder))
        {
            throw new DirectoryNotFoundException("The legacy folder does not exist.");
        }

        var reader = new LegacyTableReader(request.LegacyFolder);
        var tables = new Dictionary<string, LegacyTable>(StringComparer.Ordinal);
        foreach (var table in AllowedTables.All)
        {
            var materialise = table.Role is TableRole.Rules or TableRole.Lookup;
            tables[table.FileName] = reader.Read(table.FileName, materialise);
        }

        var manifest = new FreezeManifest(tables.Values);
        var data = LegacyDataSetLoader.Load(tables);
        var rules = RuleNormaliser.Normalise(data);
        var calc = CalcCodeCrossCheck.Run(rules);
        var analyses = RuleClassifier.ClassifyAll(rules, data.Lookups);
        var classification = new ClassificationReport(data, rules, analyses, calc);
        var vocabulary = VocabularyExtractor.Extract(data, rules);

        var rendered = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [FreezeFile] = manifest.Render(),
            [ClassificationFile] = classification.Render(),
            [VocabularyFile] = new VocabularyReport(vocabulary).Render(),
        };

        AssemblyOutput? assembly = null;
        if (request.Assemble)
        {
            try
            {
                assembly = SpikeAssembly.Run(data, rules, analyses);
            }
            catch (AssemblyException ex)
            {
                return new MigrationResult(ExitCodes.AssemblyStopped, new SortedDictionary<string, string>(StringComparer.Ordinal), [$"STOPPED assembly: {ex.Message}"]);
            }
        }

        // The drafts and the assembly report pass the same privacy check as the reports.
        var assembled = assembly is null
            ? []
            : assembly.Drafts.Select(d => KeyValuePair.Create("drafts/" + d.Key, d.Value)).Append(KeyValuePair.Create(SpikeAssembly.ReportFile, assembly.Report)).ToArray();

        var labels = data.Outcomes.Select(o => o.Label).Concat(data.Conditions.Select(c => c.Value)).ToArray();
        var leaks = ReportLeakCheck.Find(data.Rules, labels, rendered.Concat(assembled)).ToList();
        var counts = new CountsReport(manifest, data, rules, classification, vocabulary, request.ExpectedRules, leaks);
        var countsText = counts.Render();
        var countsLeaks = ReportLeakCheck.Find(data.Rules, labels, [new KeyValuePair<string, string>(CountsFile, countsText)]);
        leaks.AddRange(countsLeaks);

        var messages = new List<string>
        {
            $"Legacy tables read: {manifest.Entries.Count} allow-listed files, {manifest.Entries.Sum(e => (long)e.Rows):N0} rows (credential and personal-data files excluded by name, never opened).",
            $"Rules: {data.Rules.Count:N0} (expected {request.ExpectedRules:N0}).",
            $"Review comparisons that differ: {counts.ReviewDifferences}.",
        };

        var reports = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (counts.HardFailure || leaks.Count > 0)
        {
            foreach (var check in counts.Checks.Where(c => c.Hard && !c.Passed))
            {
                messages.Add($"FAILED hard check: {check.Section} / {check.Item}: expected {check.Expected}, measured {check.Actual}.");
            }

            foreach (var leak in leaks)
            {
                messages.Add($"FAILED privacy check: {leak}.");
            }

            // counts.md explains the failure; the other reports are withheld. A leaking counts.md is withheld too.
            if (countsLeaks.Count == 0)
            {
                reports[CountsFile] = countsText;
            }

            return new MigrationResult(ExitCodes.SelfCheckFailed, reports, messages);
        }

        if (request.Freeze)
        {
            reports[FreezeFile] = rendered[FreezeFile];
        }

        if (request.Classify)
        {
            reports[ClassificationFile] = rendered[ClassificationFile];
        }

        if (request.Vocabulary)
        {
            reports[VocabularyFile] = rendered[VocabularyFile];
        }

        reports[CountsFile] = countsText;
        if (assembly is null)
        {
            return new MigrationResult(ExitCodes.Ok, reports, messages);
        }

        reports[SpikeAssembly.ReportFile] = assembly.Report;
        messages.AddRange(assembly.Messages);
        return new MigrationResult(ExitCodes.Ok, reports, messages) { Drafts = assembly.Drafts };
    }
}
