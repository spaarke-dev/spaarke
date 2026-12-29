using NodaTime;
using Spaarke.Rules.Cli.Bundle;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// <c>build-bundle [content-folder] --release-id id --version-label label [--effective-date yyyy-MM-dd] [--out folder]
/// [--engine-version v] [--record-build-time] [--allow-uncited-drafts] [--updatable-field path]... [--accept-doubt key]...</c> (task 201, FR-10, FR-13): validates the release
/// exactly as <c>validate</c> does (the same <see cref="ContentTree.Load"/> and <see cref="ValidateCommand.Check"/>, at the Publish
/// stage), and only when there is no error packs it into <c>bundle.json</c> (one canonical JSON document) and <c>manifest.json</c>
/// (release id, label, hashes, versions, calendars with their provisional days, assurance counts) in the output folder, which defaults
/// to <c>releases/{version-label}</c> under the content folder. A release with an error builds nothing and exits 1: no file is
/// written, an earlier bundle in the output folder is left as it was.
/// <c>--allow-uncited-drafts</c> (task 213) turns RV026 on a migrated or Helios draft into a warning (<see cref="UncitedDraftPolicy"/>);
/// nothing else is relaxed. A rule with an open question for a patent attorney builds nothing unless <c>--accept-doubt</c> names it, and
/// neither do migrated or Helios drafts without the list of these questions (<see cref="OpenDoubts"/>); the list of an assembled tree says
/// which questions <c>assemble</c> has asked already.
/// </summary>
/// <remarks>
/// The same content and options give the same two files byte for byte. The manifest holds no time unless
/// <c>--record-build-time</c> is given, and then only in the manifest, outside the hashed bundle. There is no signing in R1
/// (assumption A2): the bundle hash is the integrity check the importer (task 210) verifies. Exit codes: 0 built (warnings allowed),
/// 1 errors, 2 usage.
/// </remarks>
internal static class BuildBundleCommand
{
    /// <summary>The bundle file name in the output folder.</summary>
    public const string BundleFileName = "bundle.json";

    /// <summary>The manifest file name in the output folder.</summary>
    public const string ManifestFileName = "manifest.json";

    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "--release-id", "--version-label", "--effective-date", "--out", "--engine-version", "--updatable-field", OpenDoubts.Option,
    };

    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "--record-build-time", UncitedDraftPolicy.Flag };

    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr) =>
        Run(args, stdout, stderr, TimeProvider.System);

    /// <summary>Runs the command with an explicit clock (only read for <c>--record-build-time</c>).</summary>
    internal static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr, TimeProvider clock)
    {
        var arguments = CliArguments.Parse(args, ValueOptions, Flags, out var error);
        if (arguments is null)
        {
            stderr.WriteLine(error + " " + Program.Usage);
            return ExitCodes.Usage;
        }

        var options = ReadOptions(arguments, clock, out error);
        if (options is null)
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
        var migrated = tree.Rules.Any(r => OpenDoubts.IsMigrated(r.Document));
        if (OpenDoubts.Accept(folder, tree.Rules.Select(r => r.Document?.RuleKey).OfType<string>(), migrated, arguments.Values(OpenDoubts.Option), stdout) is null)
        {
            stdout.WriteLine("No bundle was built.");
            return ExitCodes.Errors;
        }

        var findings = new List<CliFinding>(tree.Findings);
        var validation = ValidateCommand.Check(tree, RuleValidationStage.Publish, arguments.Values("--updatable-field"));
        findings.AddRange(arguments.Has(UncitedDraftPolicy.Flag) ? UncitedDraftPolicy.Apply(validation, tree) : validation);

        BundleResult? built = null;
        if (!findings.Any(f => f.Severity == ContentSeverity.Error))
        {
            built = BundleBuilder.Build(tree, options);
            findings.AddRange(built.Findings);
        }

        findings.Sort(CliFinding.Order);
        CommandSupport.Print(stdout, findings, $"Checked {tree.Artifacts.Count} release file(s)");
        if (built?.Bundle is not { } bundle || built.Manifest is not { } manifest || findings.Any(f => f.Severity == ContentSeverity.Error))
        {
            stdout.WriteLine("No bundle was built.");
            return ExitCodes.Errors;
        }

        var outFolder = Path.GetFullPath(arguments.Value("--out") ?? Path.Combine(folder, "releases", options.VersionLabel));
        Directory.CreateDirectory(outFolder);
        WriteBoth(outFolder, bundle, manifest.ToUtf8());
        stdout.WriteLine(
            "Built release " + manifest.ReleaseId + " (" + manifest.VersionLabel + "): " + manifest.Artifacts.Count + " artifact(s), "
            + manifest.BundleBytes + " bytes, bundle hash " + manifest.BundleHash + ".");
        stdout.WriteLine("Wrote " + Path.Combine(outFolder, BundleFileName) + " and " + Path.Combine(outFolder, ManifestFileName) + ".");
        return ExitCodes.Ok;
    }

    // Both files are written under temporary names first, then moved over the old ones, so a failed write never leaves a new bundle
    // beside the previous manifest (the importer would refuse the pair, but the folder should not hold one).
    private static void WriteBoth(string folder, byte[] bundle, byte[] manifest)
    {
        var bundlePath = Path.Combine(folder, BundleFileName);
        var manifestPath = Path.Combine(folder, ManifestFileName);
        string[] temporary = [bundlePath + ".tmp", manifestPath + ".tmp"];
        try
        {
            File.WriteAllBytes(temporary[0], bundle);
            File.WriteAllBytes(temporary[1], manifest);
            File.Move(temporary[0], bundlePath, overwrite: true);
            File.Move(temporary[1], manifestPath, overwrite: true);
        }
        finally
        {
            foreach (var path in temporary)
            {
                File.Delete(path);
            }
        }
    }

    private static BundleOptions? ReadOptions(CliArguments arguments, TimeProvider clock, out string error)
    {
        error = string.Empty;
        var releaseId = arguments.Value("--release-id");
        var versionLabel = arguments.Value("--version-label");
        if (releaseId is null || versionLabel is null)
        {
            error = "build-bundle needs --release-id and --version-label.";
            return null;
        }

        var effectiveDate = arguments.Value("--effective-date");
        var engineVersion = arguments.Value("--engine-version") ?? BundleEnvironment.EngineVersion;

        // The identity values go into the hashed bundle and the manifest: refuse the ones the manifest would refuse, as a usage error.
        try
        {
            ReleaseManifest.ValidateIdentity(releaseId, versionLabel, effectiveDate);
        }
        catch (ReleaseManifestException ex)
        {
            error = "Invalid release option: " + ex.Message;
            return null;
        }

        if (string.IsNullOrWhiteSpace(engineVersion))
        {
            error = "--engine-version must not be empty.";
            return null;
        }

        Instant? builtAt = arguments.Has("--record-build-time") ? Instant.FromDateTimeOffset(clock.GetUtcNow()) : null;
        return new BundleOptions(releaseId, versionLabel, effectiveDate, engineVersion, builtAt);
    }
}
