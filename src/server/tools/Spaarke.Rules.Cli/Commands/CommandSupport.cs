using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>What the three commands share: finding the content folder, printing findings and the exit code.</summary>
internal static class CommandSupport
{
    /// <summary>
    /// The content folder of a command: the positional argument, else <c>content/docketing</c> found from <c>Spaarke.sln</c>. Returns
    /// null after writing the reason to <paramref name="stderr"/> when there is none or it does not exist (a usage error).
    /// </summary>
    public static string? ResolveContentFolder(CliArguments arguments, TextWriter stderr)
    {
        var folder = arguments.ContentFolder ?? ContentTree.FindDefaultRoot();
        if (folder is null)
        {
            stderr.WriteLine("No content folder given and no content/docketing found above the current folder (looked for Spaarke.sln): pass the content folder.");
            return null;
        }

        if (!Directory.Exists(folder))
        {
            stderr.WriteLine("The content folder '" + folder + "' does not exist.");
            return null;
        }

        return folder;
    }

    /// <summary>Prints <paramref name="findings"/> one per line, in the given order, then a count line.</summary>
    public static void Print(TextWriter stdout, IReadOnlyList<CliFinding> findings, string subject)
    {
        foreach (var finding in findings)
        {
            stdout.WriteLine(finding);
        }

        var errors = findings.Count(f => f.Severity == ContentSeverity.Error);
        var warnings = findings.Count - errors;
        stdout.WriteLine(subject + ": " + errors + " error(s), " + warnings + " warning(s).");
    }

    /// <summary>The exit code of a run: <see cref="ExitCodes.Errors"/> when any finding is an error.</summary>
    public static int ExitCodeOf(IEnumerable<CliFinding> findings) =>
        findings.Any(f => f.Severity == ContentSeverity.Error) ? ExitCodes.Errors : ExitCodes.Ok;
}
