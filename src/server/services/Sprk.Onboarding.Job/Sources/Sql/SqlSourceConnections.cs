using System.Data.Common;
using Azure.Core;
using Microsoft.Data.SqlClient;

namespace Sprk.Onboarding.Job.Sources.Sql;

/// <summary>The sql source's connections: encrypted, read-only in intent, with the job's own Entra token and no password (ADR-028).</summary>
internal static class SqlSourceConnections
{
    public const string TokenScope = "https://database.windows.net/.default";

    public static string ConnectionString(SqlSourceOptions options, string database) => new SqlConnectionStringBuilder
    {
        DataSource = options.Server,
        InitialCatalog = database,
        Encrypt = SqlConnectionEncryptOption.Mandatory,
        TrustServerCertificate = false,
        ApplicationIntent = ApplicationIntent.ReadOnly,
        ConnectTimeout = options.ConnectTimeoutSeconds,
        CommandTimeout = options.CommandTimeoutSeconds,
        ApplicationName = "Sprk.Onboarding.Job",
    }.ConnectionString;

    /// <summary>
    /// Builds unopened connections that ask <paramref name="credential"/> for their token. The one callback serves every connection, so
    /// they share a pool.
    /// </summary>
    public static Func<string, DbConnection> Entra(Func<TokenCredential> credential)
    {
        Func<SqlAuthenticationParameters, CancellationToken, Task<SqlAuthenticationToken>> token = async (_, ct) =>
        {
            var access = await credential().GetTokenAsync(new TokenRequestContext([TokenScope]), ct).ConfigureAwait(false);
            return new SqlAuthenticationToken(access.Token, access.ExpiresOn);
        };
        return connectionString => new SqlConnection(connectionString) { AccessTokenCallback = token };
    }
}
