using System.Text.RegularExpressions;

namespace Sprk.Onboarding.Job.Sources.Sql;

/// <summary>
/// The sql source's server and time limits, from the job's own configuration (section <c>Onboarding:Sources:Sql</c>). The server stands
/// here and never in a mapping definition: the job's access token is sent to it (ADR-028). Checked when the adapter is used, not at start.
/// </summary>
internal sealed partial class SqlSourceOptions
{
    public const string SectionName = "Onboarding:Sources:Sql";

    public const string ServerSuffix = ".database.windows.net";

    private const int MaxHostName = 253;
    private const int MaxConnectTimeoutSeconds = 300;
    private const int MaxCommandTimeoutSeconds = 86_400;

    /// <summary>The Azure SQL server's host name, for example <c>example.database.windows.net</c>. No prefix, port or instance.</summary>
    public string? Server { get; set; }

    /// <summary>How long opening a connection may take; long enough for a paused database to wake.</summary>
    public int ConnectTimeoutSeconds { get; set; } = 60;

    /// <summary>How long one wait for the server may take.</summary>
    public int CommandTimeoutSeconds { get; set; } = 600;

    /// <summary>Refuses a configuration the adapter cannot use. A message names the option, never its value.</summary>
    public void Check()
    {
        if (string.IsNullOrEmpty(Server))
        {
            throw new SourceReadException(SourceErrorCodes.SqlServerMissing, $"The job has no {SectionName}:Server.");
        }

        if (Server.Length > MaxHostName || !HostName().IsMatch(Server) || !Server.EndsWith(ServerSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new SourceReadException(
                SourceErrorCodes.SqlServerInvalid,
                $"{SectionName}:Server must be a host name that ends in {ServerSuffix}, with no prefix, port, instance or other setting.");
        }

        if (ConnectTimeoutSeconds is < 1 or > MaxConnectTimeoutSeconds || CommandTimeoutSeconds is < 1 or > MaxCommandTimeoutSeconds)
        {
            throw new SourceReadException(
                SourceErrorCodes.SqlConfigurationInvalid,
                $"{SectionName}:ConnectTimeoutSeconds must be between 1 and {MaxConnectTimeoutSeconds}, CommandTimeoutSeconds between 1 and {MaxCommandTimeoutSeconds}.");
        }
    }

    // Labels of ASCII letters, digits and inner hyphens. No RegexOptions.IgnoreCase: it would let look-alike letters in.
    [GeneratedRegex(@"^([A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?\.)+[A-Za-z]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostName();
}
