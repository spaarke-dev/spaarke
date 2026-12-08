namespace BffEdgeColumns;

/// <summary>
/// Entry point only. The tool's logic is <see cref="EdgeColumnsCli"/>, which Spaarke.ArchTests compiles in and tests (a test
/// project has an entry point of its own, so this file is not linked there).
/// </summary>
public static class Program
{
    public static int Main(string[] args) => EdgeColumnsCli.Run(args, Console.Out, Console.Error);
}
