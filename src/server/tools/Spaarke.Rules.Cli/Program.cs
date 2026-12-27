using Spaarke.Rules.Cli.Commands;

namespace Spaarke.Rules.Cli;

/// <summary>
/// Entry point of the content CLI (task 200, FR-10): the gate the content CI (task 202) calls over <c>content/docketing/</c>.
/// <code>
/// Spaarke.Rules.Cli validate [content-folder] [--stage load|publish] [--updatable-field path]...
/// Spaarke.Rules.Cli analyze  [content-folder] [--stage load|publish] [--ip-filing-types file] [--with-validator] [--updatable-field path]...
/// Spaarke.Rules.Cli golden   [content-folder] [--allow-no-rules]
/// Spaarke.Rules.Cli build-bundle [content-folder] --release-id id --version-label label [--effective-date yyyy-MM-dd] [--out folder] [--engine-version v] [--record-build-time] [--allow-uncited-drafts] [--updatable-field path]... [--accept-doubt key]...
/// Spaarke.Rules.Cli assemble [content-folder] --drafts folder --out folder [--report folder] [--label label] [--updatable-field path]... [--accept-doubt key]...
/// </code>
/// Exit codes are in <see cref="ExitCodes"/>: 0 clean, 1 errors, 2 usage. Warnings never change the exit code. The content folder
/// defaults to <c>content/docketing</c> under the folder holding <c>Spaarke.sln</c>. Task 201 added <c>build-bundle</c>; task 211
/// adds <c>diff</c> here.
/// </summary>
public static class Program
{
    /// <summary>The usage text, printed for <c>--help</c> and after a usage error.</summary>
    internal const string Usage =
        "Usage: Spaarke.Rules.Cli <validate|analyze|golden|build-bundle|assemble> [content-folder] [options]. "
        + "validate: [--stage load|publish] [--updatable-field path]...; "
        + "analyze: [--stage load|publish] [--ip-filing-types file] [--with-validator] [--updatable-field path]...; "
        + "golden: [--allow-no-rules] (pass when no rule was evaluated; otherwise that fails the run); "
        + "build-bundle: --release-id id --version-label label [--effective-date yyyy-MM-dd] [--out folder] [--engine-version v] [--record-build-time] [--allow-uncited-drafts] [--updatable-field path]... [--accept-doubt key]... "
        + "(writes bundle.json and manifest.json, default folder releases/{version-label}); "
        + "assemble: --drafts folder --out folder [--report folder] [--label label] [--updatable-field path]... [--accept-doubt key]... (curated content plus every migrated draft into one tree, with a coverage report). Exit codes: 0 clean, 1 errors, 2 usage.";

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    /// <summary>Runs the CLI over <paramref name="args"/> and returns the exit code; output goes to the two writers.</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
        {
            stderr.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        var rest = args.Skip(1).ToArray();
        try
        {
            switch (args[0])
            {
                case "validate":
                    return ValidateCommand.Run(rest, stdout, stderr);
                case "analyze":
                    return AnalyzeCommand.Run(rest, stdout, stderr);
                case "golden":
                    return GoldenCommand.Run(rest, stdout, stderr);
                case "build-bundle":
                    return BuildBundleCommand.Run(rest, stdout, stderr);
                case "assemble":
                    return AssembleCommand.Run(rest, stdout, stderr);
                case "--help" or "-h" or "help":
                    stdout.WriteLine(Usage);
                    return ExitCodes.Ok;
                default:
                    stderr.WriteLine("Unknown command '" + args[0] + "'. " + Usage);
                    return ExitCodes.Usage;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file that cannot be read is a failed gate, not a usage error.
            stderr.WriteLine("Input problem: " + ex.Message);
            return ExitCodes.Errors;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A crash is a failed gate too, and with the documented code, not whatever the runtime picks for an unhandled exception.
            stderr.WriteLine("Internal error: " + ex);
            return ExitCodes.Errors;
        }
    }
}
