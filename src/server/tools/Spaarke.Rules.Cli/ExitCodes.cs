namespace Spaarke.Rules.Cli;

/// <summary>The process exit codes of the CLI (task 200): the contract the content CI gate relies on.</summary>
public static class ExitCodes
{
    /// <summary>The command ran and found no error. Warnings do not change the exit code.</summary>
    public const int Ok = 0;

    /// <summary>The command ran and found at least one error (or a suite failed).</summary>
    public const int Errors = 1;

    /// <summary>The command line is wrong: unknown command, unknown or incomplete option, bad value or no content folder.</summary>
    public const int Usage = 2;
}
