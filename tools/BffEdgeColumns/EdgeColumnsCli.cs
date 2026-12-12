using System.Text.Json;

namespace BffEdgeColumns;

/// <summary>
/// <c>BffEdgeColumns &lt;publish-folder&gt; [--out &lt;file&gt;]</c> — prints (or writes to a file) the distinct
/// <c>(table, column)</c> pairs of the BFF in that folder, as JSON, sorted:
/// <c>{"assembly":"Sprk.Bff.Api.dll","count":N,"columns":[{"table":"…","column":"…"}]}</c>.
/// Exit 0 on success; 2 usage; 3 folder or DLL missing; 4 type, member or list missing or empty; 5 any other read fault.
/// A non-zero exit prints nothing to stdout and makes the deploy stop (fail closed).
/// </summary>
public static class EdgeColumnsCli
{
    public const int ExitUsage = 2;

    private const string Usage = "usage: BffEdgeColumns <publish-folder> [--out <file>]";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? folder = null;
        string? outFile = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length)
                outFile = args[++i];
            else if (folder is null && !args[i].StartsWith("--", StringComparison.Ordinal))
                folder = args[i];
            else
            {
                stderr.WriteLine(Usage);
                return ExitUsage;
            }
        }
        if (folder is null)
        {
            stderr.WriteLine(Usage);
            return ExitUsage;
        }

        try
        {
            var columns = EdgeColumnReader.Read(folder);
            var json = JsonSerializer.Serialize(
                new
                {
                    assembly = EdgeColumnReader.AssemblyFileName,
                    count = columns.Count,
                    columns = columns.Select(c => new { table = c.Table, column = c.Column }),
                },
                new JsonSerializerOptions { WriteIndented = true });
            if (outFile is null)
                stdout.WriteLine(json);
            else
                File.WriteAllText(outFile, json);
            return 0;
        }
        catch (EdgeColumnReadException e)
        {
            stderr.WriteLine($"BffEdgeColumns: {e.Message}");
            return e.ExitCode;
        }
        catch (Exception e)
        {
            stderr.WriteLine($"BffEdgeColumns: {e.GetType().Name}: {e.Message}");
            return EdgeColumnReader.ExitReadFault;
        }
    }
}
