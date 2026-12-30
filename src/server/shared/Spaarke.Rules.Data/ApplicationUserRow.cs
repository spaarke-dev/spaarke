using Microsoft.Xrm.Sdk;

namespace Spaarke.Rules.Data;

/// <summary>Whether a <c>systemuser</c> row is an application user's. The BFF's <c>ApplicationUserCheck</c> answers from here too.</summary>
internal static class ApplicationUserRow
{
    /// <summary>The systemuser column that distinguishes an application user from a human.</summary>
    internal const string ApplicationIdAttribute = "applicationid";

    /// <summary>The answer from a <c>systemuser</c> row read with <see cref="ApplicationIdAttribute"/>.</summary>
    internal static bool IsApplicationUser(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!row.Contains(ApplicationIdAttribute) || row[ApplicationIdAttribute] is null)
        {
            return false;
        }

        return row[ApplicationIdAttribute] switch
        {
            Guid g => g != Guid.Empty,
            string s => Guid.TryParse(s, out var parsed) && parsed != Guid.Empty,
            _ => true,
        };
    }
}
